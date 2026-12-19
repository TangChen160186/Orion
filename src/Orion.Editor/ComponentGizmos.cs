using Orion.UI;

namespace Orion.Editor;

/// <summary>
/// Scene-view component gizmos: type icons, range / frustum / collider wireframes and direct-manipulation handles.
///   Camera    : camera icon + projection frustum (dim when not selected, bright when selected); drag the FOV /
///               orthographic-size handle on the upper view-cone edge and the far-clip handle on the forward axis.
///   Light     : sun / bulb icon; point lights show their range sphere with a range handle; spot lights show outer and
///               inner cones with range / outer-angle / inner-angle handles; directional lights show direction rays.
///   Colliders : green (cyan when trigger) wireframes for Box / Sphere / Capsule / Mesh colliders on every active object;
///               the selected object's collider adds edit handles (box faces, sphere radius, capsule radius + height).
/// Handles use relative axis drags (delta along a world-space line), so they never jump when grabbed, coalesce into a
/// single undo entry and never steal the mouse while a transform gizmo axis is hovered.
/// </summary>
public static class ComponentGizmos
{
    static UIDrawList D => Gui.Draw;
    static UIInput In => Gui.In;

    enum HKind { PointRange, SpotRange, SpotOuter, SpotInner, CamFov, CamFar, BoxFace, SphereRadius, CapsuleRadius, CapsuleHeight }

    sealed class Handle
    {
        public string Id, Key, Tip, Label;
        public HKind Kind;
        public Component Comp;
        public Vector3 WorldPos, AxisOrigin, AxisDir;
        public float Aux;          // camera FOV handle depth / spot cross-section depth
        public int Axis, Sign;     // box face axis + outward sign
    }

    sealed class IconInfo
    {
        public GameObject Go;
        public Vector2 Pos;
        public float Radius;
        public bool Selected;
    }

    sealed class DragState
    {
        public HKind Kind;
        public string Id, Key, Label, Tip;
        public Component Comp;
        public GameObject Go;
        public Vector3 AxisOrigin, AxisDir;
        public float StartT;
        public bool AxisOk;
        public float Aux, Radial0;                 // FOV handle depth + half extent; spot cross-section depth + rim radius
        public float Range0, Far0, Angle0, Inner0; // scalar snapshots
        public Vector3 Size0, Center0;
        public float Radius0, Height0;
        public int Axis, Sign;
    }

    static readonly List<Handle> _handles = new();
    static readonly List<IconInfo> _icons = new();
    static DragState _drag;
    static string _hoverId, _hoverKey;

    // ---- colours
    static readonly Color CameraColor = Color.Hex(0xD8E6F5);
    static readonly Color CameraFrustumColor = Color.Hex(0x8FB8E6);
    static readonly Color ColliderColor = Color.Hex(0x6FD36A);
    static readonly Color TriggerColor = Color.Hex(0x55D6E6);
    static readonly Color HandleFill = new(1f, 1f, 1f, 0.94f);
    static readonly Color HandleHover = Color.Hex(0xFFD24A);
    static readonly Color HandleActive = Color.Hex(0xFFE98A);

    // ---- state probes (tests / overlays)
    /// <summary>True while a component handle is hovered or dragged (the Scene click picking must not run).</summary>
    public static bool Hovering => _drag != null || _hoverId != null;
    public static bool IsDragging => _drag != null;
    public static string HoveredHandleId => _drag?.Id ?? _hoverId;
    /// <summary>Suffix key of the hovered / dragged handle ("box.x+", "radius", "light.range", "cam.fov", ...).</summary>
    public static string HoveredHandleKey => _drag?.Key ?? _hoverKey;
    public static string ActiveHandleId => _drag?.Id;
    public static int HandleCount => _handles.Count;
    public static int IconCount => _icons.Count;

    public static void Cancel()
    {
        _drag = null; _hoverId = null; _hoverKey = null; _handles.Clear();
    }

    // ================================================================== visuals (icons + wireframes)
    /// <summary>Draws every component gizmo visual (clipped to the Scene viewport). Call before the transform gizmo so the
    /// transform handles stay on top; also records icon screen rects for <see cref="PickIcon"/>.</summary>
    public static void DrawVisuals(EditorApp app, Rect vp)
    {
        _icons.Clear();
        if (!app.SceneGizmos || app.Playing || vp.width < 8 || vp.height < 8) return;
        var selected = new HashSet<GameObject>(GizmoController.SelectionTargets(app));
        float aspect = vp.width / MathF.Max(1f, vp.height);
        Matrix4x4 vpM = app.SceneCam.GetViewProjection(aspect);
        Gui.PushClip(vp);

        // 1) dim wireframes of unselected objects, then bright wireframes / ranges of the selection
        foreach (var go in app.Scene.AllGameObjects())
        {
            if (go == null || !go.ActiveInHierarchy || app.IsLayerHidden(go.Layer) || selected.Contains(go)) continue;
            DrawObjectWires(app, vp, vpM, go, false);
        }
        foreach (var go in selected)
        {
            if (go == null || !go || !go.ActiveInHierarchy || app.IsLayerHidden(go.Layer)) continue;
            DrawObjectWires(app, vp, vpM, go, true);
        }

        // 2) icons: unselected first, selected last (so the selected icon + label sits on top)
        for (int pass = 0; pass < 2; pass++)
        {
            bool wantSelected = pass == 1;
            foreach (var go in app.Scene.AllGameObjects())
            {
                if (go == null || !go.ActiveInHierarchy || app.IsLayerHidden(go.Layer)) continue;
                bool isSel = selected.Contains(go);
                if (isSel != wantSelected) continue;
                foreach (var comp in go.Components)
                {
                    if (comp == null || !comp.Enabled) continue;
                    if (comp is Camera cam && !cam.IsSceneViewCamera) DrawGizmoIcon(app, vp, vpM, go, cam, isSel, 0);
                    else if (comp is Light l) DrawGizmoIcon(app, vp, vpM, go, l, isSel, l.Type == LightType.Directional ? 1 : 2);
                }
            }
        }
        Gui.PopClip();
    }

    static void DrawObjectWires(EditorApp app, Rect vp, Matrix4x4 vpM, GameObject go, bool selected)
    {
        foreach (var comp in go.Components)
        {
            if (comp == null || !comp.Enabled) continue;
            // ranges / frustums are only drawn for the selection so the scene stays readable (icons are always visible)
            if (comp is Camera cam && !cam.IsSceneViewCamera) { if (selected) DrawCameraFrustum(vp, vpM, cam); }
            else if (comp is Light l) { if (selected) DrawLightRange(app, vp, vpM, l); }
            else if (comp is Collider col) DrawColliderWire(vp, vpM, col, selected);
        }
    }

    // ------------------------------------------------------------------ camera frustum
    static void DrawCameraFrustum(Rect vp, Matrix4x4 vpM, Camera cam)
    {
        const float aspect = 16f / 9f;
        var tr = cam.Transform;
        Vector3 pos = tr.Position, right = tr.Rotation * Vector3.right, up = tr.Rotation * Vector3.up, fwd = tr.Forward.normalized;
        float near = MathF.Max(0.01f, cam.NearClipPlane), far = MathF.Max(near + 0.01f, cam.FarClipPlane);
        float tanHalf = MathF.Tan(Mathf.Clamp(cam.FieldOfView, 1f, 179f) * 0.5f * Mathf.Deg2Rad);
        float nearH = cam.Orthographic ? cam.OrthographicSize : tanHalf * near;
        float farH = cam.Orthographic ? cam.OrthographicSize : tanHalf * far;
        float nearW = nearH * aspect, farW = farH * aspect;
        var nc = new Vector3[4];
        var fc = new Vector3[4];
        for (int i = 0; i < 4; i++)
        {
            float sx = (i == 1 || i == 2) ? 1f : -1f;
            float sy = (i == 2 || i == 3) ? 1f : -1f;
            nc[i] = pos + fwd * near + right * (sx * nearW) + up * (sy * nearH);
            fc[i] = pos + fwd * far + right * (sx * farW) + up * (sy * farH);
        }
        Color col = CameraFrustumColor.WithAlpha(0.88f);
        float th = 1.6f;
        for (int i = 0; i < 4; i++)
        {
            WorldLine(vpM, vp, nc[i], nc[(i + 1) & 3], th, col);
            WorldLine(vpM, vp, fc[i], fc[(i + 1) & 3], th, col);
            WorldLine(vpM, vp, nc[i], fc[i], th * 0.85f, col.WithAlpha(0.62f));
        }
        // brighter top edge (reads as the "up" side of the camera frame)
        Color accent = Color.Lerp(CameraColor, Color.white, 0.25f).WithAlpha(0.95f);
        WorldLine(vpM, vp, fc[3], fc[2], th * 1.25f, accent);
        WorldLine(vpM, vp, nc[3], nc[2], th * 1.25f, accent);
    }

    // ------------------------------------------------------------------ light ranges
    static void DrawLightRange(EditorApp app, Rect vp, Matrix4x4 vpM, Light l)
    {
        var tr = l.Transform;
        Vector3 pos = tr.Position;
        Color baseCol = LightVisualColor(l);
        if (l.Type == LightType.Directional)
        {
            Vector3 f = tr.Forward.normalized;
            Vector3 side = MathF.Abs(f.y) > 0.95f ? Vector3.right : Vector3.Cross(Vector3.up, f).normalized;
            float len = Mathf.Clamp(Vector3.Distance(pos, app.SceneCam.Position) * 0.14f, 1.4f, 3.5f);
            for (int i = -1; i <= 1; i++)
            {
                Vector3 start = pos + side * (i * 0.5f);
                Vector3 end = start + f * (i == 0 ? len : len * 0.78f);
                float a = i == 0 ? 0.95f : 0.55f;
                WorldLine(vpM, vp, start, end, i == 0 ? 2.0f : 1.4f, baseCol.WithAlpha(a));
                float blen = i == 0 ? len * 0.24f : len * 0.2f;
                WorldLine(vpM, vp, end, end - f * blen + side * (blen * 0.55f), i == 0 ? 2.0f : 1.4f, baseCol.WithAlpha(a));
                WorldLine(vpM, vp, end, end - f * blen - side * (blen * 0.55f), i == 0 ? 2.0f : 1.4f, baseCol.WithAlpha(a));
            }
            return;
        }
        float R = MathF.Max(0.05f, l.Range);
        if (l.Type == LightType.Point)
        {
            DrawEllipse(vpM, vp, pos, Vector3.right * R, Vector3.forward * R, 44, 1.5f, baseCol.WithAlpha(0.72f));
            DrawEllipse(vpM, vp, pos, Vector3.right * R, Vector3.up * R, 44, 1.5f, baseCol.WithAlpha(0.52f));
            DrawEllipse(vpM, vp, pos, Vector3.forward * R, Vector3.up * R, 44, 1.5f, baseCol.WithAlpha(0.52f));
            return;
        }
        // spot: outer + inner cone
        Vector3 fwd = tr.Forward.normalized;
        LightBasis(fwd, out var u, out var v);
        Vector3 baseC = pos + fwd * R;
        float ro = MathF.Tan(Mathf.Clamp(l.SpotAngle, 1f, 178f) * 0.5f * Mathf.Deg2Rad) * R;
        DrawEllipse(vpM, vp, baseC, u * ro, v * ro, 40, 1.7f, baseCol.WithAlpha(0.82f));
        for (int k = 0; k < 4; k++)
        {
            float ang = k * Mathf.PI * 0.5f;
            Vector3 rim = baseC + (u * MathF.Cos(ang) + v * MathF.Sin(ang)) * ro;
            WorldLine(vpM, vp, pos, rim, 1.5f, baseCol.WithAlpha(0.72f));
        }
        if (l.InnerSpotAngle > 0.5f)
        {
            float ri = MathF.Tan(Mathf.Clamp(l.InnerSpotAngle, 0f, 89f) * 0.5f * Mathf.Deg2Rad) * R;
            Color innerCol = Color.Lerp(baseCol, Color.white, 0.4f);
            DrawEllipse(vpM, vp, baseC, u * ri, v * ri, 32, 1.2f, innerCol.WithAlpha(0.5f));
            for (int k = 0; k < 4; k++)
            {
                float ang = k * Mathf.PI * 0.5f + Mathf.PI * 0.25f;
                Vector3 rim = baseC + (u * MathF.Cos(ang) + v * MathF.Sin(ang)) * ri;
                WorldLine(vpM, vp, pos, rim, 1.1f, innerCol.WithAlpha(0.38f));
            }
        }
    }

    // ------------------------------------------------------------------ collider wireframes
    static void DrawColliderWire(Rect vp, Matrix4x4 vpM, Collider col, bool selected)
    {
        var go = col.GameObject;
        if (go == null) return;
        Transform tr = go.Transform;
        Matrix4x4 l2w = tr.LocalToWorldMatrix;
        Color c = (col.IsTrigger ? TriggerColor : ColliderColor);
        c = c.WithAlpha(selected ? 0.95f : 0.30f);
        float th = selected ? 1.8f : 1.2f;
        switch (col)
        {
            case BoxCollider bc:
                DrawLocalBoxWire(vp, vpM, l2w, bc.Center, bc.Size * 0.5f, th, c);
                break;
            case SphereCollider sc:
                {
                    float r = MathF.Max(0.001f, sc.Radius);
                    Vector3 wc = l2w.MultiplyPoint3x4(sc.Center);
                    Vector3 wx = l2w.MultiplyVector(Vector3.right) * r, wy = l2w.MultiplyVector(Vector3.up) * r, wz = l2w.MultiplyVector(Vector3.forward) * r;
                    DrawEllipse(vpM, vp, wc, wx, wy, 32, th, c);
                    DrawEllipse(vpM, vp, wc, wx, wz, 32, th, c);
                    DrawEllipse(vpM, vp, wc, wy, wz, 32, th, c);
                    break;
                }
            case CapsuleCollider cc:
                {
                    float r = MathF.Min(MathF.Max(0.001f, cc.Radius), MathF.Max(0.001f, cc.Height * 0.5f));
                    float hh = MathF.Max(0f, cc.Height * 0.5f - r);
                    Vector3 wc = l2w.MultiplyPoint3x4(cc.Center);
                    Vector3 wx = l2w.MultiplyVector(Vector3.right) * r, wy = l2w.MultiplyVector(Vector3.up) * r, wz = l2w.MultiplyVector(Vector3.forward) * r;
                    Vector3 off = l2w.MultiplyVector(Vector3.up) * hh;
                    Vector3 top = wc + off, bot = wc - off;
                    // cap rings (local XZ plane)
                    DrawEllipse(vpM, vp, top, wx, wz, 32, th, c);
                    if (hh > 1e-4f) DrawEllipse(vpM, vp, bot, wx, wz, 32, th, c);
                    // hemispherical caps in the local XY and ZY planes
                    DrawArc(vpM, vp, top, wx, wy, 0f, MathF.PI, 18, th, c);
                    DrawArc(vpM, vp, bot, wx, wy, MathF.PI, MathF.PI * 2f, 18, th, c);
                    DrawArc(vpM, vp, top, wz, wy, 0f, MathF.PI, 18, th, c);
                    DrawArc(vpM, vp, bot, wz, wy, MathF.PI, MathF.PI * 2f, 18, th, c);
                    break;
                }
            case MeshCollider mc:
                {
                    string guid = mc.MeshGuid;
                    if (string.IsNullOrEmpty(guid))
                    {
                        var mf = go.GetComponent<MeshFilter>();
                        if (mf != null && mf.Enabled) guid = mf.MeshGuid;
                    }
                    var mesh = guid != null ? Orion.Assets.AssetDatabase.LoadMesh(guid) : null;
                    if (mesh == null) break;
                    DrawLocalBoxWire(vp, vpM, l2w, mesh.Bounds.center, mesh.Bounds.extents, th, c);
                    break;
                }
        }
    }

    static void DrawLocalBoxWire(Rect vp, Matrix4x4 vpM, Matrix4x4 l2w, Vector3 center, Vector3 half, float thickness, Color color)
    {
        var w = new Vector3[8];
        for (int i = 0; i < 8; i++)
        {
            Vector3 local = center + new Vector3((i & 1) == 0 ? -half.x : half.x, (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z);
            w[i] = l2w.MultiplyPoint3x4(local);
        }
        for (int i = 0; i < 8; i++)
        {
            if ((i & 1) == 0) WorldLine(vpM, vp, w[i], w[i | 1], thickness, color);
            if ((i & 2) == 0) WorldLine(vpM, vp, w[i], w[i | 2], thickness, color);
            if ((i & 4) == 0) WorldLine(vpM, vp, w[i], w[i | 4], thickness, color);
        }
    }

    // ------------------------------------------------------------------ icons
    static void DrawGizmoIcon(EditorApp app, Rect vp, Matrix4x4 vpM, GameObject go, Component comp, bool selected, int kind)
    {
        Vector3 wp = comp.Transform.Position;
        Vector4 c = vpM.MultiplyPoint4(wp, 1f);
        if (c.w <= 0.05f) return;
        Vector2 sp = NdcToScreen(vp, c);
        if (!vp.Expand(24f).Contains(sp)) return;

        float size = selected ? 28f : 24f;
        var box = new Rect(sp.x - size * 0.5f, sp.y - size * 0.5f, size, size);
        Color col, glyph;
        if (comp is Camera) { col = CameraColor; glyph = Color.Hex(0xE8F2FF); }
        else { col = LightVisualColor((Light)comp); glyph = col; }
        if (selected) glyph = Color.Lerp(glyph, Color.white, 0.35f);

        D.Shadow(box, 5f, 3f, new Color(0, 0, 0, selected ? 0.5f : 0.3f));
        D.Rect(box, new Color(0.07f, 0.08f, 0.10f, selected ? 0.9f : 0.64f), 5f);
        D.Border(box, new Color(col.r, col.g, col.b, selected ? 0.95f : 0.55f), 5f, selected ? 1.6f : 1.1f);
        var gr = new Rect(box.x + 4f, box.y + 4f, size - 8f, size - 8f);
        if (kind == 0) Icons.CameraFlat(gr, glyph);
        else if (kind == 1) Icons.Sun(gr, glyph);
        else Icons.LightFlat(gr, glyph);

        _icons.Add(new IconInfo { Go = go, Pos = sp, Radius = size * 0.5f + 2f, Selected = selected });

        if (!selected) return;
        string title = go.Name;
        string sub = comp is Camera cam
            ? (cam.Orthographic ? $"Orthographic {cam.OrthographicSize:0.##}  ·  Far {cam.FarClipPlane:0.#}" : $"Perspective  ·  FOV {cam.FieldOfView:0.#}°  ·  Far {cam.FarClipPlane:0.#}")
            : LightSummary((Light)comp);
        float tw = MathF.Max(Gui.TextWidth(title, 11), Gui.TextWidth(sub, 10));
        float lw = tw + 16f, lh = 35f;
        var lr = new Rect(Mathf.Clamp(sp.x - lw * 0.5f, vp.x + 4f, MathF.Max(vp.x + 4f, vp.xMax - lw - 4f)), sp.y + size * 0.5f + 4f, lw, lh);
        D.Rect(lr, new Color(0.05f, 0.06f, 0.08f, 0.78f), 4f);
        D.Border(lr, new Color(col.r, col.g, col.b, 0.4f), 4f, 1f);
        Gui.Label(new Rect(lr.x, lr.y + 1f, lr.width, 16f), title, Color.white, TextAlign.Center, 11);
        Gui.Label(new Rect(lr.x, lr.y + 16f, lr.width, 15f), sub, new Color(0.84f, 0.88f, 0.93f, 0.95f), TextAlign.Center, 10);
    }

    static string LightSummary(Light l) => l.Type switch
    {
        LightType.Directional => $"Directional  ·  Intensity {l.Intensity:0.##}",
        LightType.Point => $"Point  ·  Range {l.Range:0.##}",
        _ => $"Spot  ·  Range {l.Range:0.#}  ·  {l.SpotAngle:0.#}° / {l.InnerSpotAngle:0.#}°"
    };

    static Color LightVisualColor(Light l)
    {
        Color c = Color.Lerp(l.Color, Color.white, 0.25f);
        float m = MathF.Max(c.r, MathF.Max(c.g, c.b));
        if (m <= 1e-3f) return new Color(1f, 0.85f, 0.5f, 1f);
        if (m < 0.62f) { float k = 0.62f / m; c = new Color(c.r * k, c.g * k, c.b * k, 1f); }
        return new Color(MathF.Min(1f, c.r), MathF.Min(1f, c.g), MathF.Min(1f, c.b), 1f);
    }

    /// <summary>Top-most icon under the mouse (icons are recorded by the last <see cref="DrawVisuals"/> call).</summary>
    public static GameObject PickIcon(Rect vp, Vector2 mouse)
    {
        if (!vp.Contains(mouse)) return null;
        for (int i = _icons.Count - 1; i >= 0; i--)
        {
            var ic = _icons[i];
            if (ic.Go == null || !ic.Go) continue;
            if (Vector2.Distance(ic.Pos, mouse) <= ic.Radius) return ic.Go;
        }
        return null;
    }

    /// <summary>Screen position of the icon of a camera / light GameObject as drawn on the last frame (tests).</summary>
    public static bool TryGetIconScreenPoint(GameObject go, out Vector2 pos)
    {
        for (int i = _icons.Count - 1; i >= 0; i--) if (ReferenceEquals(_icons[i].Go, go)) { pos = _icons[i].Pos; return true; }
        pos = default; return false;
    }

    // ================================================================== handles: hit-test, drag, draw
    static void BuildHandles(EditorApp app, Rect vp)
    {
        _handles.Clear();
        if (!app.SceneGizmos || app.Playing || vp.width < 8 || vp.height < 8) return;
        float aspect = vp.width / MathF.Max(1f, vp.height);
        Matrix4x4 vpM = app.SceneCam.GetViewProjection(aspect);
        foreach (var go in GizmoController.SelectionTargets(app))
        {
            if (go == null || !go || !go.ActiveInHierarchy || app.IsLayerHidden(go.Layer)) continue;
            foreach (var comp in go.Components.ToArray())
            {
                if (comp == null || comp.IsDestroyed || !comp.Enabled) continue;
                if (comp is Camera cam && !cam.IsSceneViewCamera) AddCameraHandles(app, vp, vpM, cam);
                else if (comp is Light l) AddLightHandles(app, vp, vpM, l);
                else if (comp is Collider col) AddColliderHandles(vp, vpM, col);
            }
        }
    }

    static void AddCameraHandles(EditorApp app, Rect vp, Matrix4x4 vpM, Camera cam)
    {
        var tr = cam.Transform;
        Vector3 pos = tr.Position, f = tr.Forward.normalized, up = tr.Up.normalized;
        float d = Mathf.Clamp(cam.NearClipPlane * 12f, 0.6f, 2.5f);
        float half = cam.Orthographic ? cam.OrthographicSize : d * MathF.Tan(Mathf.Clamp(cam.FieldOfView, 1f, 179f) * 0.5f * Mathf.Deg2Rad);
        Vector3 fovW = pos + f * d + up * half;
        if (InScreen(vpM, vp, fovW))
            _handles.Add(new Handle
            {
                Id = $"cam{cam.InstanceId}.fov", Key = "cam.fov", Kind = HKind.CamFov, Comp = cam,
                WorldPos = fovW, AxisOrigin = pos + f * d, AxisDir = up, Aux = d,
                Tip = cam.Orthographic ? $"Ortho Size {cam.OrthographicSize:0.##}" : $"Field of View {cam.FieldOfView:0.#}°",
                Label = cam.Orthographic ? "Edit Camera Ortho Size" : "Edit Camera FOV"
            });
        float h = VisibleDepth(app, vp, vpM, pos, f, cam.FarClipPlane, MathF.Max(cam.NearClipPlane, 0.4f));
        Vector3 farW = pos + f * h;
        if (InScreen(vpM, vp, farW))
            _handles.Add(new Handle
            {
                Id = $"cam{cam.InstanceId}.far", Key = "cam.far", Kind = HKind.CamFar, Comp = cam,
                WorldPos = farW, AxisOrigin = pos, AxisDir = f,
                Tip = $"Far Clip {cam.FarClipPlane:0.##}", Label = "Edit Camera Far Clip"
            });
    }

    static void AddLightHandles(EditorApp app, Rect vp, Matrix4x4 vpM, Light l)
    {
        if (l.Type == LightType.Directional) return; // direction is edited with the rotate tool
        var tr = l.Transform;
        Vector3 pos = tr.Position;
        float range = MathF.Max(0.05f, l.Range);
        if (l.Type == LightType.Point)
        {
            float h = MathF.Max(0.05f, VisibleDepth(app, vp, vpM, pos, Vector3.up, range, 0.2f) * 0.88f);
            Vector3 w = pos + Vector3.up * h;
            if (InScreen(vpM, vp, w))
                _handles.Add(new Handle
                {
                    Id = $"light{l.InstanceId}.range", Key = "light.range", Kind = HKind.PointRange, Comp = l,
                    WorldPos = w, AxisOrigin = pos, AxisDir = Vector3.up, Tip = $"Range {l.Range:0.##}", Label = "Edit Light Range"
                });
            return;
        }
        Vector3 f = tr.Forward.normalized;
        LightBasis(f, out var u, out var v);
        // handles live on a cross-section of the cone that stays comfortably inside the viewport
        float vis = VisibleDepth(app, vp, vpM, pos, f, range, 0.35f);
        float hd = MathF.Max(0.1f, vis * 0.62f);
        Vector3 c = pos + f * hd;
        if (InScreen(vpM, vp, c))
            _handles.Add(new Handle
            {
                Id = $"light{l.InstanceId}.range", Key = "light.range", Kind = HKind.SpotRange, Comp = l,
                WorldPos = c, AxisOrigin = pos, AxisDir = f, Tip = $"Range {l.Range:0.##}", Label = "Edit Light Range"
            });
        Vector3[] cand = { u, -u, v, -v, (u + v).normalized, (u - v).normalized, (-u + v).normalized, (-u - v).normalized };
        float rOut = MathF.Tan(Mathf.Clamp(l.SpotAngle, 1f, 170f) * 0.5f * Mathf.Deg2Rad) * hd;
        Vector3 wOutDir = u;
        foreach (var d in cand) if (InScreen(vpM, vp, c + d * rOut)) { wOutDir = d; break; }
        if (InScreen(vpM, vp, c + wOutDir * rOut))
            _handles.Add(new Handle
            {
                Id = $"light{l.InstanceId}.spot", Key = "light.spot", Kind = HKind.SpotOuter, Comp = l,
                WorldPos = c + wOutDir * rOut, AxisOrigin = c, AxisDir = wOutDir, Aux = hd, Tip = $"Spot Angle {l.SpotAngle:0.#}°", Label = "Edit Spot Angle"
            });
        if (l.InnerSpotAngle > 0.5f && l.InnerSpotAngle < l.SpotAngle - 0.2f)
        {
            // inner-angle handle sits inside the outer rim (45° around the cone from the outer handle), picking a visible radial direction
            Vector3 perp = Vector3.Cross(f, wOutDir).normalized;
            Vector3[] inCand = { (wOutDir + perp).normalized, (wOutDir - perp).normalized, (-wOutDir + perp).normalized, (-wOutDir - perp).normalized, wOutDir, -wOutDir, perp, -perp };
            float rIn = MathF.Tan(Mathf.Clamp(l.InnerSpotAngle, 0f, 88f) * 0.5f * Mathf.Deg2Rad) * hd;
            Vector3 wInDir = default; bool found = false;
            foreach (var d in inCand) if (InScreen(vpM, vp, c + d * rIn)) { wInDir = d; found = true; break; }
            if (found)
                _handles.Add(new Handle
                {
                    Id = $"light{l.InstanceId}.inner", Key = "light.inner", Kind = HKind.SpotInner, Comp = l,
                    WorldPos = c + wInDir * rIn, AxisOrigin = c, AxisDir = wInDir, Aux = hd, Tip = $"Inner Angle {l.InnerSpotAngle:0.#}°", Label = "Edit Inner Spot Angle"
                });
        }
    }

    static void AddColliderHandles(Rect vp, Matrix4x4 vpM, Collider col)
    {
        var tr = col.GameObject.Transform;
        Matrix4x4 l2w = tr.LocalToWorldMatrix;
        switch (col)
        {
            case BoxCollider bc:
                {
                    Vector3 c = bc.Center, half = bc.Size * 0.5f;
                    for (int a = 0; a < 3; a++)
                    {
                        for (int s = -1; s <= 1; s += 2)
                        {
                            Vector3 local = c; local[a] += s * half[a];
                            Vector3 w = l2w.MultiplyPoint3x4(local);
                            if (!InScreen(vpM, vp, w)) continue;
                            Vector3 outward = (tr.Rotation * UnitAxis(a)) * s;
                            string an = a == 0 ? "x" : a == 1 ? "y" : "z";
                            string sg = s > 0 ? "+" : "-";
                            _handles.Add(new Handle
                            {
                                Id = $"col{col.InstanceId}.box.{an}{sg}", Key = $"box.{an}{sg}", Kind = HKind.BoxFace, Comp = col,
                                WorldPos = w, AxisOrigin = w, AxisDir = outward, Axis = a, Sign = s,
                                Tip = $"Size {(a == 0 ? "X" : a == 1 ? "Y" : "Z")} {bc.Size[a]:0.###}", Label = "Edit Collider Size"
                            });
                        }
                    }
                    break;
                }
            case SphereCollider sc:
                {
                    Vector3 w = l2w.MultiplyPoint3x4(sc.Center + new Vector3(sc.Radius, 0f, 0f));
                    if (InScreen(vpM, vp, w))
                        _handles.Add(new Handle
                        {
                            Id = $"col{col.InstanceId}.radius", Key = "radius", Kind = HKind.SphereRadius, Comp = col,
                            WorldPos = w, AxisOrigin = w, AxisDir = (tr.Rotation * Vector3.right).normalized,
                            Tip = $"Radius {sc.Radius:0.###}", Label = "Edit Collider Radius"
                        });
                    break;
                }
            case CapsuleCollider cc:
                {
                    float r = MathF.Min(MathF.Max(0.001f, cc.Radius), MathF.Max(0.001f, cc.Height * 0.5f));
                    Vector3 wR = l2w.MultiplyPoint3x4(cc.Center + new Vector3(r, 0f, 0f));
                    if (InScreen(vpM, vp, wR))
                        _handles.Add(new Handle
                        {
                            Id = $"col{col.InstanceId}.radius", Key = "radius", Kind = HKind.CapsuleRadius, Comp = col,
                            WorldPos = wR, AxisOrigin = wR, AxisDir = (tr.Rotation * Vector3.right).normalized,
                            Tip = $"Radius {cc.Radius:0.###}", Label = "Edit Collider Radius"
                        });
                    Vector3 wH = l2w.MultiplyPoint3x4(cc.Center + new Vector3(0f, cc.Height * 0.5f, 0f));
                    if (InScreen(vpM, vp, wH))
                        _handles.Add(new Handle
                        {
                            Id = $"col{col.InstanceId}.height", Key = "height", Kind = HKind.CapsuleHeight, Comp = col,
                            WorldPos = wH, AxisOrigin = wH, AxisDir = (tr.Rotation * Vector3.up).normalized,
                            Tip = $"Height {cc.Height:0.###}", Label = "Edit Collider Height"
                        });
                    break;
                }
        }
    }

    /// <summary>Hover / drag bookkeeping for the component edit handles. Runs BEFORE the transform gizmo: a component
    /// handle directly under the mouse wins over a transform axis (the gizmo skips its own hit-test while
    /// <see cref="Hovering"/> is true, so a collider face handle lying on a move axis stays grabbable); while the
    /// transform gizmo itself is dragging, the component handles stay passive.</summary>
    public static void PreInteract(EditorApp app, Rect vp)
    {
        BuildHandles(app, vp);
        bool usable = app.SceneGizmos && !app.Playing && app.SelectedObject != null && app.Tool != 3 && vp.width >= 8 && vp.height >= 8;
        if (!usable) { _drag = null; _hoverId = null; _hoverKey = null; return; }
        float aspect = vp.width / MathF.Max(1f, vp.height);
        Matrix4x4 vpM = app.SceneCam.GetViewProjection(aspect);
        if (_drag != null)
        {
            if (!In.LeftDown) { _drag = null; }
            else { ApplyDrag(app, vp); BuildHandles(app, vp); return; } // rebuild so drawn handles track the edited value
        }
        if (GizmoController.IsDragging) { _hoverId = null; _hoverKey = null; return; }
        bool overVp = vp.Contains(In.MousePos) && !Gui.PopupOpen && !Gui.IsEditing && !Gui.InPopup;
        string hit = null; float best = 12f;
        if (overVp)
        {
            foreach (var h in _handles)
            {
                Vector2 sp = ProjectToScreen(vpM, vp, h.WorldPos, out bool front);
                if (!front) continue;
                float d = Vector2.Distance(sp, In.MousePos);
                if (d <= 12f && d < best) { best = d; hit = h.Id; }
            }
        }
        _hoverId = hit;
        _hoverKey = hit != null ? _handles.FirstOrDefault(x => x.Id == hit)?.Key : null;
        if (hit != null && In.LeftPressed)
        {
            var h = _handles.FirstOrDefault(x => x.Id == hit);
            if (h != null) { StartDrag(app, vp, h); BuildHandles(app, vp); }
        }
    }

    /// <summary>Draws the edit handles + value tooltip (after the transform gizmo so handles sit on top of its axes).</summary>
    public static void DrawHandles(EditorApp app, Rect vp)
    {
        if (_handles.Count == 0) return;
        float aspect = vp.width / MathF.Max(1f, vp.height);
        Matrix4x4 vpM = app.SceneCam.GetViewProjection(aspect);
        Gui.PushClip(vp);
        string activeId = _drag?.Id;
        foreach (var h in _handles)
        {
            Vector2 sp = ProjectToScreen(vpM, vp, h.WorldPos, out bool front);
            if (!front || !vp.Expand(4f).Contains(sp)) continue;
            bool active = activeId != null && h.Id == activeId;
            bool hover = activeId == null && _hoverId != null && h.Id == _hoverId;
            DrawHandle(sp, active, hover);
        }
        string tip = null; Vector2 tipAt = In.MousePos;
        if (_drag != null) tip = _drag.Tip;
        else if (_hoverId != null)
        {
            var hh = _handles.FirstOrDefault(x => x.Id == _hoverId);
            if (hh != null) { tip = hh.Tip; Vector2 sp = ProjectToScreen(vpM, vp, hh.WorldPos, out bool ok); if (ok) tipAt = sp; }
        }
        if (!string.IsNullOrEmpty(tip)) DrawTip(vp, tipAt, tip);
        Gui.PopClip();
    }

    static void StartDrag(EditorApp app, Rect vp, Handle h)
    {
        var cam = app.SceneCam;
        Vector3 rayDir = GizmoController.MouseRayDir(app, vp, In.MousePos);
        float t0 = GizmoController.AxisParam(cam.Position, rayDir, h.AxisOrigin, h.AxisDir, out bool ok);
        var d = new DragState
        {
            Kind = h.Kind, Id = h.Id, Key = h.Key, Label = h.Label, Tip = h.Tip, Comp = h.Comp, Go = h.Comp.GameObject,
            Axis = h.Axis, Sign = h.Sign, AxisOrigin = h.AxisOrigin, AxisDir = h.AxisDir, StartT = t0, AxisOk = ok, Aux = h.Aux
        };
        switch (h.Comp)
        {
            case Camera c:
                d.Radial0 = c.Orthographic ? c.OrthographicSize : d.Aux * MathF.Tan(Mathf.Clamp(c.FieldOfView, 1f, 179f) * 0.5f * Mathf.Deg2Rad);
                d.Far0 = c.FarClipPlane;
                break;
            case Light l:
                d.Range0 = l.Range; d.Angle0 = l.SpotAngle; d.Inner0 = l.InnerSpotAngle;
                if (h.Kind == HKind.SpotOuter) d.Radial0 = d.Aux * MathF.Tan(Mathf.Clamp(l.SpotAngle, 1f, 170f) * 0.5f * Mathf.Deg2Rad);
                else if (h.Kind == HKind.SpotInner) d.Radial0 = d.Aux * MathF.Tan(Mathf.Clamp(l.InnerSpotAngle, 0f, 88f) * 0.5f * Mathf.Deg2Rad);
                break;
            case BoxCollider bc:
                d.Size0 = bc.Size; d.Center0 = bc.Center;
                break;
            case SphereCollider sc:
                d.Radius0 = sc.Radius;
                break;
            case CapsuleCollider cc:
                d.Radius0 = cc.Radius; d.Height0 = cc.Height; d.Center0 = cc.Center;
                break;
        }
        if (app.AnimClip != null && app.AnimationTarget != null && app.AnimationTarget == d.Go) app.PauseAnimPreview();
        _drag = d; _hoverId = h.Id;
        Gui.ConsumeClick();
    }

    static void ApplyDrag(EditorApp app, Rect vp)
    {
        var d = _drag;
        if (d.Comp == null || d.Comp.IsDestroyed || d.Go == null || !d.Go) { _drag = null; return; }
        var cam = app.SceneCam;
        Vector3 rayDir = GizmoController.MouseRayDir(app, vp, In.MousePos);
        float t = GizmoController.AxisParam(cam.Position, rayDir, d.AxisOrigin, d.AxisDir, out bool ok);
        float delta = ok && d.AxisOk ? t - d.StartT : 0f;
        var tr = d.Go.Transform;
        app.SetUndoLabel(d.Label);
        switch (d.Kind)
        {
            case HKind.PointRange:
            case HKind.SpotRange:
                {
                    var l = (Light)d.Comp;
                    l.Range = Mathf.Clamp(d.Range0 + delta, 0.1f, 1000f);
                    d.Tip = $"Range {l.Range:0.##}";
                    break;
                }
            case HKind.SpotOuter:
                {
                    var l = (Light)d.Comp;
                    float h = MathF.Max(0.05f, d.Aux);
                    float r = MathF.Max(0.01f, d.Radial0 + delta);
                    float ang = Mathf.Clamp(2f * MathF.Atan(r / h) * Mathf.Rad2Deg, 1f, 170f);
                    l.SpotAngle = ang;
                    if (l.InnerSpotAngle > ang) l.InnerSpotAngle = ang;
                    d.Tip = $"Spot Angle {l.SpotAngle:0.#}°";
                    break;
                }
            case HKind.SpotInner:
                {
                    var l = (Light)d.Comp;
                    float h = MathF.Max(0.05f, d.Aux);
                    float r = MathF.Max(0f, d.Radial0 + delta);
                    l.InnerSpotAngle = Mathf.Clamp(2f * MathF.Atan(r / h) * Mathf.Rad2Deg, 0f, l.SpotAngle);
                    d.Tip = $"Inner Angle {l.InnerSpotAngle:0.#}°";
                    break;
                }
            case HKind.CamFov:
                {
                    var c = (Camera)d.Comp;
                    float half = MathF.Max(0.02f, d.Radial0 + delta * 0.6f); // damped so a small drag doesn't swing the FOV wildly
                    if (c.Orthographic) { c.OrthographicSize = Mathf.Clamp(half, 0.05f, 500f); d.Tip = $"Ortho Size {c.OrthographicSize:0.##}"; }
                    else
                    {
                        float fov = 2f * MathF.Atan(half / MathF.Max(0.05f, d.Aux)) * Mathf.Rad2Deg;
                        c.FieldOfView = Mathf.Clamp(fov, 5f, 150f);
                        d.Tip = $"Field of View {c.FieldOfView:0.#}°";
                    }
                    break;
                }
            case HKind.CamFar:
                {
                    var c = (Camera)d.Comp;
                    // the far handle is clamped into the viewport when the far plane is huge: scale the drag with distance
                    float k = MathF.Max(1f, d.Far0 / 25f);
                    c.FarClipPlane = Mathf.Clamp(d.Far0 + delta * k, c.NearClipPlane + 0.1f, 10000f);
                    d.Tip = $"Far Clip {c.FarClipPlane:0.##}";
                    break;
                }
            case HKind.BoxFace:
                {
                    var bc = (BoxCollider)d.Comp;
                    float s = ScaleAlongLocalAxis(tr, d.Axis);
                    float localMove = delta * d.Sign / s;          // signed shift of the dragged face in local space
                    float newSize = MathF.Max(0.001f, d.Size0[d.Axis] + localMove * d.Sign);
                    float actual = newSize - d.Size0[d.Axis];
                    var size = d.Size0; size[d.Axis] = newSize;
                    var ctr = d.Center0; ctr[d.Axis] = d.Center0[d.Axis] + actual * 0.5f * d.Sign; // opposite face stays fixed
                    bc.Size = size; bc.Center = ctr;
                    d.Tip = $"Size {(d.Axis == 0 ? "X" : d.Axis == 1 ? "Y" : "Z")} {newSize:0.###}";
                    break;
                }
            case HKind.SphereRadius:
                {
                    var sc = (SphereCollider)d.Comp;
                    float s = ScaleAlongLocalAxis(tr, 0);
                    sc.Radius = MathF.Max(0.001f, d.Radius0 + delta / s);
                    d.Tip = $"Radius {sc.Radius:0.###}";
                    break;
                }
            case HKind.CapsuleRadius:
                {
                    var cc = (CapsuleCollider)d.Comp;
                    float s = ScaleAlongLocalAxis(tr, 0);
                    float maxR = MathF.Max(0.001f, cc.Height * 0.5f);
                    cc.Radius = Mathf.Clamp(d.Radius0 + delta / s, 0.001f, maxR);
                    d.Tip = $"Radius {cc.Radius:0.###}";
                    break;
                }
            case HKind.CapsuleHeight:
                {
                    var cc = (CapsuleCollider)d.Comp;
                    float s = ScaleAlongLocalAxis(tr, 1);
                    float newH = MathF.Max(2f * cc.Radius, d.Height0 + delta / s);
                    float actual = newH - d.Height0;
                    cc.Height = newH;
                    var ctr = d.Center0; ctr.y = d.Center0.y + actual * 0.5f; // bottom cap stays fixed
                    cc.Center = ctr;
                    d.Tip = $"Height {newH:0.###}";
                    break;
                }
        }
    }

    static float ScaleAlongLocalAxis(Transform tr, int axis)
    {
        float v = MathF.Abs(tr.LossyScale[axis]);
        return v < 1e-4f ? 1f : v;
    }

    static void DrawHandle(Vector2 sp, bool active, bool hover)
    {
        float s = active || hover ? 10.5f : 8.5f;
        var r = new Rect(sp.x - s * 0.5f, sp.y - s * 0.5f, s, s);
        D.Shadow(r, 2f, 3f, new Color(0, 0, 0, 0.5f));
        D.Rect(r, active ? HandleActive : hover ? HandleHover : HandleFill, 2f);
        D.Border(r, new Color(0.05f, 0.05f, 0.06f, 0.88f), 2f, 1.2f);
    }

    static void DrawTip(Rect vp, Vector2 at, string text)
    {
        float w = Gui.TextWidth(text, 11) + 16f, h = 21f;
        float x = Mathf.Clamp(at.x + 14f, vp.x + 4f, MathF.Max(vp.x + 4f, vp.xMax - w - 4f));
        float y = Mathf.Clamp(at.y - 28f, vp.y + 4f, MathF.Max(vp.y + 4f, vp.yMax - h - 4f));
        var r = new Rect(x, y, w, h);
        D.Shadow(r, 4f, 4f, new Color(0, 0, 0, 0.45f));
        D.Rect(r, new Color(0.09f, 0.1f, 0.12f, 0.95f), 4f);
        D.Border(r, new Color(1f, 1f, 1f, 0.24f), 4f, 1f);
        Gui.Label(r, text, Color.white, TextAlign.Center, 11);
    }

    // ================================================================== test probes
    /// <summary>Screen position of an edit handle of the current selection. <paramref name="key"/> may be a full id
    /// ("col123.box.x+") or a suffix key ("box.x+", "radius", "cam.fov", "light.spot", ...).</summary>
    public static bool TryGetHandleScreenPoint(EditorApp app, Rect vp, string key, out Vector2 screen)
    {
        screen = default;
        if (key == null || !app.SceneGizmos || app.Playing) return false;
        float aspect = vp.width / MathF.Max(1f, vp.height);
        Matrix4x4 vpM = app.SceneCam.GetViewProjection(aspect);
        BuildHandles(app, vp);
        foreach (var h in _handles)
        {
            if (!(h.Id == key || h.Key == key || h.Id.EndsWith("." + key) || h.Key.EndsWith("." + key))) continue;
            Vector2 sp = ProjectToScreen(vpM, vp, h.WorldPos, out bool front);
            if (!front) continue;
            screen = sp; return true;
        }
        return false;
    }

    /// <summary>World-space drag axis (origin + direction) of a handle of the current selection (tests: computes the screen drag direction).</summary>
    public static bool TryGetHandleAxis(EditorApp app, Rect vp, string key, out Vector3 origin, out Vector3 dir)
    {
        origin = default; dir = default;
        if (key == null || !app.SceneGizmos || app.Playing) return false;
        BuildHandles(app, vp);
        foreach (var h in _handles)
        {
            if (!(h.Id == key || h.Key == key || h.Id.EndsWith("." + key) || h.Key.EndsWith("." + key))) continue;
            origin = h.AxisOrigin; dir = h.AxisDir; return true;
        }
        return false;
    }

    /// <summary>Keys ("box.x+", "light.range", ...) of every handle currently offered for the selection.</summary>
    public static List<string> CurrentHandleKeys(EditorApp app, Rect vp)
    {
        BuildHandles(app, vp);
        return _handles.Select(h => h.Key).ToList();
    }

    // ================================================================== helpers
    static Vector3 UnitAxis(int a) => a == 0 ? Vector3.right : a == 1 ? Vector3.up : Vector3.forward;

    static void LightBasis(Vector3 f, out Vector3 u, out Vector3 v)
    {
        Vector3 up = MathF.Abs(f.y) > 0.95f ? Vector3.right : Vector3.up;
        u = Vector3.Cross(f, up).normalized;
        v = Vector3.Cross(f, u).normalized;
    }

    static Vector2 NdcToScreen(Rect vp, Vector4 c)
    {
        float iw = 1f / c.w;
        return new Vector2(vp.x + (c.x * iw * 0.5f + 0.5f) * vp.width, vp.y + (0.5f - c.y * iw * 0.5f) * vp.height);
    }

    static Vector2 ProjectToScreen(Matrix4x4 vpM, Rect vp, Vector3 world, out bool front)
    {
        Vector4 c = vpM.MultiplyPoint4(world, 1f);
        front = c.w > 0.03f;
        return front ? NdcToScreen(vp, c) : new Vector2(-10000, -10000);
    }

    static bool InScreen(Matrix4x4 vpM, Rect vp, Vector3 world)
    {
        Vector2 sp = ProjectToScreen(vpM, vp, world, out bool front);
        return front && vp.Inset(4f).Contains(sp);
    }

    /// <summary>Largest depth in [minDepth, want] along origin + dir * d whose projection still lies inside the viewport
    /// (keeps far-away handles such as the far clip of a 300 m camera or a spot range tip reachable with the mouse).</summary>
    static float VisibleDepth(EditorApp app, Rect vp, Matrix4x4 vpM, Vector3 origin, Vector3 dir, float want, float minDepth)
    {
        minDepth = MathF.Min(minDepth, want);
        if (want <= minDepth + 1e-4f) return want;
        Rect safe = vp.Inset(16f);
        float last = minDepth; bool seen = false;
        const int N = 32;
        for (int i = 0; i <= N; i++)
        {
            float d = minDepth + (want - minDepth) * (i / (float)N);
            Vector2 sp = ProjectToScreen(vpM, vp, origin + dir * d, out bool front);
            if (!front) { if (seen && i > 0) { /* went behind the camera after being visible: stop */ break; } continue; }
            if (safe.Contains(sp)) { last = d; seen = true; }
            else if (seen) break;
        }
        return seen ? last : minDepth;
    }

    static void WorldLine(Matrix4x4 vpM, Rect vp, Vector3 a, Vector3 b, float thickness, Color color)
    {
        const float wMin = 0.03f;
        Vector4 ca = vpM.MultiplyPoint4(a, 1f), cb = vpM.MultiplyPoint4(b, 1f);
        if (ca.w < wMin && cb.w < wMin) return;
        if (ca.w < wMin) { float t = (wMin - ca.w) / (cb.w - ca.w); ca = ca + (cb - ca) * t; }
        else if (cb.w < wMin) { float t = (wMin - cb.w) / (ca.w - cb.w); cb = cb + (ca - cb) * t; }
        Vector2 pa = NdcToScreen(vp, ca), pb = NdcToScreen(vp, cb);
        const float m = 400f;
        if ((pa.x < vp.x - m && pb.x < vp.x - m) || (pa.x > vp.xMax + m && pb.x > vp.xMax + m) ||
            (pa.y < vp.y - m && pb.y < vp.y - m) || (pa.y > vp.yMax + m && pb.y > vp.yMax + m)) return;
        D.Line(pa, pb, thickness, color);
    }

    static void DrawEllipse(Matrix4x4 vpM, Rect vp, Vector3 center, Vector3 u, Vector3 v, int segments, float thickness, Color color)
        => DrawArc(vpM, vp, center, u, v, 0f, Mathf.PI * 2f, segments, thickness, color);

    static void DrawArc(Matrix4x4 vpM, Rect vp, Vector3 center, Vector3 u, Vector3 v, float a0, float a1, int segments, float thickness, Color color)
    {
        Vector3 prev = center + u * MathF.Cos(a0) + v * MathF.Sin(a0);
        for (int i = 1; i <= segments; i++)
        {
            float a = a0 + (a1 - a0) * (i / (float)segments);
            Vector3 p = center + u * MathF.Cos(a) + v * MathF.Sin(a);
            WorldLine(vpM, vp, prev, p, thickness, color);
            prev = p;
        }
    }
}
