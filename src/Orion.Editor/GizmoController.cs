using Orion.Assets;
using Orion.UI;

namespace Orion.Editor;

/// <summary>Interactive 3D transform gizmo for the Scene view (Move / Rotate / Scale, world or local space, pivot or center).
/// A multi-selection is transformed as a group: the gizmo sits at the centre of the combined bounds and Move / Rotate / Scale
/// apply the same delta (or group rotation / scaling around that centre) to every selected object.</summary>
public static class GizmoController
{
    static UIDrawList D => Gui.Draw;
    static UIInput In => Gui.In;

    struct TargetState
    {
        public Transform T;
        public Vector3 Pos;
        public Quaternion Rot;
        public Vector3 LocalScale;
    }

    static int _hoverAxis = -1, _activeAxis = -1, _activeMode = -1;
    static Vector3 _axisDir = Vector3.right, _axisOrigin;
    static float _startT, _accumAngle, _handleLen = 1f;
    static Vector3 _startPos, _startPlanePoint, _startScale;
    static Quaternion _startRot = Quaternion.identity;
    static Vector3 _startPlaneNormal = Vector3.forward;
    static Vector2 _startMouse, _lastMouse, _screenTangent;

    // multi-object drag state
    static readonly List<TargetState> _targets = new();
    static readonly List<GameObject> _dragObjects = new();
    static Vector3 _anchorStart;

    public static bool IsDragging => _activeAxis >= 0;
    public static bool Hovering => _hoverAxis >= 0 || _activeAxis >= 0;
    public static void Cancel() { _activeAxis = -1; _hoverAxis = -1; _targets.Clear(); _dragObjects.Clear(); }

    static readonly Color[] AxisColors = { Color.Hex(0xE2524C), Color.Hex(0x6ED35E), Color.Hex(0x4E97E8) };

    static Color Hi(Color c, bool hi) => hi ? Color.Lerp(c, Color.white, 0.55f) : c;

    /// <summary>Top-most selected objects (primary selection first); a selected child of a selected parent is skipped because it follows its parent.</summary>
    public static List<GameObject> SelectionTargets(EditorApp app)
    {
        var list = app.TopMostObjects(app.Selection.Count > 0 ? app.Selection : (app.SelectedObject != null ? new List<GameObject> { app.SelectedObject } : new List<GameObject>()));
        if (list.Count == 0 && app.SelectedObject != null && app.SelectedObject && !app.SelectedObject.IsDestroyed) list.Add(app.SelectedObject);
        if (app.SelectedObject != null && list.Count > 1)
        {
            int idx = list.IndexOf(app.SelectedObject);
            if (idx > 0) { list.RemoveAt(idx); list.Insert(0, app.SelectedObject); }
        }
        return list;
    }

    /// <summary>World-space centre of the current gizmo (bounds centre of the whole selection in Center mode, active pivot in Pivot mode).</summary>
    public static Vector3 GetAnchor(EditorApp app) => AnchorFor(app, SelectionTargets(app), app.SelectedObject);

    public static void DrawAndInteract(EditorApp app, Rect vp)
    {
        if (app.Playing || app.SelectedObject == null || app.Tool == 3)
        {
            if (_activeAxis < 0) { _hoverAxis = -1; }
            return;
        }
        var go = app.SelectedObject;
        if (!go) return;
        var targets = SelectionTargets(app);
        var tr = go.Transform;
        Vector3 pos = AnchorFor(app, targets, go);
        var cam = app.SceneCam;
        float dist = Vector3.Distance(cam.Position, pos);
        float len = Mathf.Clamp(dist * 0.16f, 0.2f, 30f);
        Quaternion rot = tr.Rotation;
        var axes = new Vector3[3];
        if (app.LocalSpace || app.Tool != 0) { axes[0] = rot * Vector3.right; axes[1] = rot * Vector3.up; axes[2] = rot * Vector3.forward; }
        else { axes[0] = Vector3.right; axes[1] = Vector3.up; axes[2] = Vector3.forward; }

        bool overVp = vp.Contains(In.MousePos) && !Gui.PopupOpen && !In.Alt;
        Vector2 p0 = Project(app, vp, pos, out bool p0ok);
        if (!p0ok) { if (_activeAxis < 0) _hoverAxis = -1; return; }

        // ---------------- hit testing (when idle)
        if (_activeAxis < 0)
        {
            int hit = -1; float best = 9.5f;
            // a component edit handle directly under the mouse (collider face / radius, light range, camera FOV ...) wins
            // over the transform axes, otherwise handles lying on a move axis (e.g. sphere radius along +X) would be unreachable
            if (overVp && !ComponentGizmos.Hovering)
            {
                if (app.Tool == 1)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Vector3 u = Vector3.Cross(axes[i], MathF.Abs(axes[i].y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                        Vector3 v = Vector3.Cross(axes[i], u).normalized;
                        Vector2 prev = Vector2.zero; bool prevOk = false;
                        for (int s = 0; s <= 28; s++)
                        {
                            float a = s / 28f * MathF.PI * 2f;
                            Vector3 wp = pos + (u * MathF.Cos(a) + v * MathF.Sin(a)) * len;
                            Vector2 sp = Project(app, vp, wp, out bool ok);
                            if (s > 0 && prevOk && ok)
                            {
                                Vector2 c = ClosestOnSegment(In.MousePos, prev, sp);
                                float d = Vector2.Distance(In.MousePos, c);
                                if (d < 7.5f) { if (hit < 0 || d < best) { best = d; hit = i; } }
                            }
                            prev = sp; prevOk = ok;
                        }
                    }
                }
                else if (hit < 0)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Vector2 p1 = Project(app, vp, pos + axes[i] * len, out bool ok);
                        if (!ok) continue;
                        Vector2 c = ClosestOnSegment(In.MousePos, p0, p1);
                        float d = Vector2.Distance(In.MousePos, c);
                        // weight the arrow tip a bit larger
                        if (Vector2.Distance(In.MousePos, p1) < 9f) d = MathF.Min(d, 6f);
                        if (d < 8.5f && (hit < 0 || d < best)) { best = d; hit = i; }
                    }
                }
                // center handle only when no axis handle is hovered
                if (hit < 0 && MathF.Abs(In.MousePos.x - p0.x) < 7f && MathF.Abs(In.MousePos.y - p0.y) < 7f) hit = 3;
            }
            _hoverAxis = hit;
        }

        // ---------------- start drag
        if (_activeAxis < 0 && _hoverAxis >= 0 && In.LeftPressed)
        {
            if (app.AnimClip != null && app.AnimationTarget != null && targets.Contains(app.AnimationTarget)) app.PauseAnimPreview();
            _activeAxis = _hoverAxis; _activeMode = app.Tool;
            _handleLen = len; _startMouse = _lastMouse = In.MousePos;
            _startPos = tr.Position; _startRot = tr.Rotation; _startScale = tr.LocalScale;
            _accumAngle = 0;
            _dragObjects.Clear(); _dragObjects.AddRange(targets);
            _targets.Clear();
            foreach (var tgo in _dragObjects)
            {
                var tt = tgo.Transform;
                _targets.Add(new TargetState { T = tt, Pos = tt.Position, Rot = tt.Rotation, LocalScale = tt.LocalScale });
            }
            _anchorStart = pos;
            Vector3 rayDir = MouseRayDir(app, vp, In.MousePos);
            if (_activeAxis >= 0 && _activeAxis <= 2)
            {
                _axisDir = axes[_activeAxis].normalized; _axisOrigin = pos;
                _startT = AxisParam(cam.Position, rayDir, pos, _axisDir, out _);
            }
            else
            {
                _startPlaneNormal = -cam.Transform.Forward;
                _startPlanePoint = RayPlane(cam.Position, rayDir, pos, _startPlaneNormal);
            }
            if (_activeMode == 1 && _activeAxis >= 0 && _activeAxis <= 2)
            {
                // screen-space tangent direction for rotation drag
                Vector2 p1 = Project(app, vp, pos + _axisDir * len, out bool ok);
                Vector2 sd = (p1 - p0);
                if (sd.sqrMagnitude > 0.01f) { sd = sd.normalized; _screenTangent = new Vector2(-sd.y, sd.x); }
                else _screenTangent = new Vector2(1, 0);
            }
            Gui.ConsumeClick();
        }

        // ---------------- apply drag
        if (_activeAxis >= 0)
        {
            if (In.LeftDown && go)
            {
                string verb = _activeMode == 0 ? "Move " : _activeMode == 1 ? "Rotate " : "Scale ";
                app.SetUndoLabel(_dragObjects.Count > 1 ? verb + _dragObjects.Count + " objects" : verb + go.Name);
                Vector3 rayDir = MouseRayDir(app, vp, In.MousePos);
                Vector3 origin = cam.Position;
                bool single = _targets.Count <= 1;
                if (_activeMode == 0)
                {
                    Vector3 delta = Vector3.zero;
                    if (_activeAxis < 3)
                    {
                        float t = AxisParam(origin, rayDir, _axisOrigin, _axisDir, out bool ok);
                        if (ok) delta = _axisDir * (t - _startT);
                    }
                    else
                    {
                        Vector3 hit = RayPlane(origin, rayDir, _startPlanePoint, _startPlaneNormal);
                        delta = hit - _startPlanePoint;
                    }
                    foreach (var t in _targets) t.T.Position = t.Pos + delta;
                }
                else if (_activeMode == 1)
                {
                    Vector2 delta = In.MousePos - _lastMouse;
                    _accumAngle += Vector2.Dot(delta, _screenTangent) * 0.55f;
                    Quaternion q = Quaternion.AngleAxis(_accumAngle, _axisDir);
                    if (single)
                    {
                        // single object rotates in place around its own pivot (keeps the existing behaviour)
                        foreach (var t in _targets) { t.T.Position = t.Pos; t.T.Rotation = q * t.Rot; }
                    }
                    else
                    {
                        // group rotation: every object spins around the gizmo centre
                        foreach (var t in _targets)
                        {
                            t.T.Position = _anchorStart + q * (t.Pos - _anchorStart);
                            t.T.Rotation = q * t.Rot;
                        }
                    }
                }
                else // scale
                {
                    Vector3 factor = Vector3.one;
                    if (_activeAxis < 3)
                    {
                        float t = AxisParam(origin, rayDir, _axisOrigin, _axisDir, out bool ok);
                        float f = ok ? Mathf.Clamp(1f + (t - _startT) / MathF.Max(_handleLen, 0.05f), 0.02f, 100f) : 1f;
                        factor[_activeAxis] = f;
                    }
                    else
                    {
                        float d = (In.MousePos.x - _startMouse.x) - (In.MousePos.y - _startMouse.y);
                        float f = Mathf.Clamp(1f + d * 0.006f, 0.02f, 100f);
                        factor = new Vector3(f, f, f);
                    }
                    if (single)
                    {
                        foreach (var t in _targets) t.T.LocalScale = Vector3.Scale(t.LocalScale, factor);
                    }
                    else
                    {
                        // group scale: scales around the gizmo centre so the selection expands / contracts together
                        foreach (var t in _targets)
                        {
                            t.T.LocalScale = Vector3.Scale(t.LocalScale, factor);
                            t.T.Position = _anchorStart + Vector3.Scale(t.Pos - _anchorStart, factor);
                        }
                    }
                }
            }
            _lastMouse = In.MousePos;
            if (!In.LeftDown) { _activeAxis = -1; _targets.Clear(); _dragObjects.Clear(); }
        }

        // ---------------- draw handles (recompute anchor so they track edits immediately)
        if (_activeAxis >= 0 && go)
        {
            pos = AnchorFor(app, SelectionTargets(app), go);
            rot = tr.Rotation;
            if (app.LocalSpace || app.Tool != 0) { axes[0] = rot * Vector3.right; axes[1] = rot * Vector3.up; axes[2] = rot * Vector3.forward; }
            else { axes[0] = Vector3.right; axes[1] = Vector3.up; axes[2] = Vector3.forward; }
            p0 = Project(app, vp, pos, out _);
        }
        int hiAxis = _activeAxis >= 0 ? _activeAxis : _hoverAxis;
        Gui.PushClip(vp);
        if (app.Tool == 1) DrawRotate(app, vp, pos, axes, len, hiAxis);
        else DrawMoveScale(app, vp, pos, axes, len, hiAxis, app.Tool == 2);
        Gui.PopClip();
    }

    static void DrawMoveScale(EditorApp app, Rect vp, Vector3 pos, Vector3[] axes, float len, int hiAxis, bool scale)
    {
        Vector2 p0 = Project(app, vp, pos, out _);
        // center handle
        bool hiC = hiAxis == 3;
        var box = new Rect(p0.x - 6, p0.y - 6, 12, 12);
        D.Rect(box, hiC ? new Color(1, 1, 1, 0.38f) : new Color(1, 1, 1, 0.13f), 2f);
        D.Border(box, new Color(1, 1, 1, hiC ? 0.85f : 0.5f), 2f, 1.2f);

        for (int i = 0; i < 3; i++)
        {
            Vector2 p1 = Project(app, vp, pos + axes[i] * len, out bool ok);
            if (!ok) continue;
            bool hi = hiAxis == i;
            Color c = Hi(AxisColors[i], hi);
            Vector2 d = p1 - p0;
            float l = d.magnitude;
            if (l < 0.5f) continue;
            Vector2 dir = d / l, perp = new(-dir.y, dir.x);
            if (scale)
            {
                D.Line(p0, p1, hi ? 3.0f : 2.2f, c);
                var tip = new Rect(p1.x - 5.5f, p1.y - 5.5f, 11, 11);
                D.Rect(tip, c, 2f);
                D.Border(tip, new Color(0, 0, 0, 0.55f), 2f, 1f);
            }
            else
            {
                D.Line(p0, p1, hi ? 3.0f : 2.2f, c);
                Vector2 tip = p1 + dir * 3f;
                Vector2 baseL = p1 - dir * 5f + perp * 5f;
                Vector2 baseR = p1 - dir * 5f - perp * 5f;
                D.Triangle(tip, baseL, baseR, c);
                D.Line(tip, baseL, 1.2f, new Color(0, 0, 0, 0.5f));
                D.Line(tip, baseR, 1.2f, new Color(0, 0, 0, 0.5f));
            }
            // small axis letter near the tip
            var lr = new Rect(p1.x + dir.x * 14f - 6f, p1.y + dir.y * 14f - 7f, 14, 14);
            Gui.Label(lr, i == 0 ? "x" : i == 1 ? "y" : "z", c, TextAlign.Center, 10);
        }
    }

    static void DrawRotate(EditorApp app, Rect vp, Vector3 pos, Vector3[] axes, float len, int hiAxis)
    {
        Vector2 p0 = Project(app, vp, pos, out _);
        D.Circle(p0, 3f, new Color(1, 1, 1, 0.6f));
        for (int i = 0; i < 3; i++)
        {
            Vector3 u = Vector3.Cross(axes[i], MathF.Abs(axes[i].y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 v = Vector3.Cross(axes[i], u).normalized;
            bool hi = hiAxis == i;
            Color c = Hi(AxisColors[i], hi);
            Vector2 prev = Vector2.zero; bool prevOk = false;
            for (int s = 0; s <= 40; s++)
            {
                float a = s / 40f * MathF.PI * 2f;
                Vector2 sp = Project(app, vp, pos + (u * MathF.Cos(a) + v * MathF.Sin(a)) * len, out bool ok);
                if (s > 0 && ok && prevOk) D.Line(prev, sp, hi ? 3.2f : 2.2f, c);
                prev = sp; prevOk = ok;
            }
        }
    }

    // ---------------- math helpers (shared with ComponentGizmos)
    public static Vector2 Project(EditorApp app, Rect vp, Vector3 world, out bool ok)
    {
        var cam = app.SceneCam;
        Matrix4x4 vpM = cam.GetViewProjection(vp.width / MathF.Max(1f, vp.height));
        Vector4 clip = vpM.MultiplyPoint4(world, 1f);
        ok = clip.w > 0.001f;
        if (!ok) return new Vector2(-10000, -10000);
        float iw = 1f / clip.w;
        return new Vector2(vp.x + (clip.x * iw * 0.5f + 0.5f) * vp.width, vp.y + (0.5f - clip.y * iw * 0.5f) * vp.height);
    }

    public static Vector3 MouseRayDir(EditorApp app, Rect vp, Vector2 mouse)
    {
        var cam = app.SceneCam;
        Matrix4x4 vpM = cam.GetViewProjection(vp.width / MathF.Max(1f, vp.height));
        Matrix4x4 inv = vpM.Inverse();
        float nx = ((mouse.x - vp.x) / vp.width) * 2f - 1f, ny = 1f - ((mouse.y - vp.y) / vp.height) * 2f;
        Vector3 a = inv.MultiplyPoint(new Vector3(nx, ny, 0f));
        Vector3 b = inv.MultiplyPoint(new Vector3(nx, ny, 1f));
        return (b - a).normalized;
    }

    static Vector3 RayPlane(Vector3 origin, Vector3 dir, Vector3 planePoint, Vector3 normal)
    {
        float denom = Vector3.Dot(dir, normal);
        if (MathF.Abs(denom) < 1e-5f) return planePoint;
        float t = Vector3.Dot(planePoint - origin, normal) / denom;
        return origin + dir * t;
    }

    public static float AxisParam(Vector3 origin, Vector3 dir, Vector3 p, Vector3 a, out bool ok)
    {
        Vector3 w0 = origin - p;
        float b = Vector3.Dot(dir, a);
        float dd = Vector3.Dot(dir, w0);
        float e = Vector3.Dot(a, w0);
        float denom = 1f - b * b;
        if (MathF.Abs(denom) < 1e-4f) { ok = false; return 0; }
        ok = true;
        return (e - b * dd) / denom;
    }

    static Vector2 ClosestOnSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float l2 = ab.sqrMagnitude;
        if (l2 < 1e-5f) return a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / l2);
        return a + ab * t;
    }

    // ---------------- shared handle geometry (used by hit-testing & the automated test script)
    /// <summary>Mesh used for gizmo bounds / anchor: static MeshRenderer mesh or the bind-pose mesh of a SkinnedMeshRenderer.</summary>
    static MeshData BoundsMesh(GameObject go)
    {
        var mf = go.GetComponent<MeshFilter>();
        var mr = go.GetComponent<MeshRenderer>();
        if (mr != null && mf != null && mf.Enabled) return AssetDatabase.LoadMesh(mf.MeshGuid);
        var smr = go.GetComponent<SkinnedMeshRenderer>();
        if (smr != null && smr.Enabled) return AssetDatabase.LoadModel(smr.ModelGuid)?.Mesh;
        return null;
    }

    /// <summary>World-space AABB of an object's mesh (or a zero-size box at its pivot when it has no mesh).</summary>
    public static bool TryGetWorldBounds(GameObject go, out Bounds bounds)
    {
        var mesh = BoundsMesh(go);
        if (mesh != null)
        {
            var cs = mesh.Bounds.Corners();
            var m = go.Transform.LocalToWorldMatrix;
            Vector3 p0 = m.MultiplyPoint3x4(cs[0]);
            Vector3 min = p0, max = p0;
            for (int i = 1; i < 8; i++) { var p = m.MultiplyPoint3x4(cs[i]); min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            bounds = new Bounds { center = (min + max) * 0.5f, extents = (max - min) * 0.5f };
            return true;
        }
        bounds = new Bounds(go.Transform.Position, Vector3.zero);
        return false;
    }

    /// <summary>Single-object gizmo anchor: the pivot, or the mesh bounds centre when the toolbar is in Center mode.</summary>
    public static Vector3 GizmoAnchor(EditorApp app, GameObject go)
    {
        var tr = go.Transform;
        Vector3 pos = tr.Position;
        if (app.PivotCenter)
        {
            var mesh = BoundsMesh(go);
            if (mesh != null) pos = tr.LocalToWorldMatrix.MultiplyPoint3x4(mesh.Bounds.center);
        }
        return pos;
    }

    /// <summary>Gizmo anchor for a selection: single object bounds centre / pivot, or for a multi-selection the centre of the combined bounds (Center) / active pivot (Pivot).</summary>
    public static Vector3 AnchorFor(EditorApp app, List<GameObject> targets, GameObject primary)
    {
        if (primary == null || !primary) return Vector3.zero;
        if (!app.PivotCenter) return primary.Transform.Position;
        if (targets == null || targets.Count <= 1) return GizmoAnchor(app, primary);
        bool any = false; Bounds acc = default;
        foreach (var tgo in targets)
        {
            if (tgo == null || !tgo) continue;
            TryGetWorldBounds(tgo, out var b);
            if (!any) { acc = b; any = true; } else acc.Encapsulate(b);
        }
        return any ? acc.center : primary.Transform.Position;
    }

    static void GizmoAxes(EditorApp app, GameObject go, out Vector3[] axes, out Vector3 pos, out float len)
    {
        pos = AnchorFor(app, SelectionTargets(app), go);
        len = Mathf.Clamp(Vector3.Distance(app.SceneCam.Position, pos) * 0.16f, 0.2f, 30f);
        Quaternion rot = go.Transform.Rotation;
        axes = new Vector3[3];
        if (app.LocalSpace || app.Tool != 0) { axes[0] = rot * Vector3.right; axes[1] = rot * Vector3.up; axes[2] = rot * Vector3.forward; }
        else { axes[0] = Vector3.right; axes[1] = Vector3.up; axes[2] = Vector3.forward; }
    }

    /// <summary>Screen position of a point along an axis handle (along in 0..1), used by tests.</summary>
    public static bool GetAxisScreenPoint(EditorApp app, Rect vp, int axis, float along, out Vector2 screen)
    {
        screen = default;
        if (app.SelectedObject == null || !app.SelectedObject) return false;
        GizmoAxes(app, app.SelectedObject, out var axes, out var pos, out var len);
        Vector3 wp = pos + axes[axis].normalized * len * along;
        screen = Project(app, vp, wp, out bool ok);
        return ok;
    }

    /// <summary>Screen position of a point on a rotation ring, used by tests.</summary>
    public static bool GetRingScreenPoint(EditorApp app, Rect vp, int axis, float angle, out Vector2 screen)
    {
        screen = default;
        if (app.SelectedObject == null || !app.SelectedObject) return false;
        GizmoAxes(app, app.SelectedObject, out var axes, out var pos, out var len);
        Vector3 a = axes[axis].normalized;
        Vector3 u = Vector3.Cross(a, MathF.Abs(a.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        Vector3 v = Vector3.Cross(a, u).normalized;
        Vector3 wp = pos + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * len;
        screen = Project(app, vp, wp, out bool ok);
        return ok;
    }
}
