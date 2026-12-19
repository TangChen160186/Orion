using Orion.Assets;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    // Scripted end-to-end interaction test for the scene gizmo (--gizmo-test): drives synthetic mouse input through
    // the real frame loop, checks hover → drag → transform change → undo for Move / Rotate / Scale (incl. animated target).
    int _gtPhase = -1, _gtFrame, _gtFails;
    Vector2 _gtMouse, _gtDir;
    Vector3 _gtStartPos, _gtStartScale;
    Quaternion _gtStartRot = Quaternion.identity;
    string _gtTargetName = "";
    int _gtTool;

    public void InitGizmoTest()
    {
        _gtPhase = 0; _gtFrame = 0; _gtFails = 0; _gizmoScript = GizmoScript;
        _cgMode = false; _cgSteps.Clear(); _gtIconTarget = null; SceneGizmos = true;
        // the regression test must not depend on the user's persisted dock layout or camera pose
        Dock.ResetDefault();
        ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f);
    }

    void GtCheck(bool cond, string name)
    {
        if (!cond) { _gtFails++; Debug.LogError("GIZMOTEST FAIL: " + name); }
        else Debug.Log("GIZMOTEST ok: " + name);
    }

    void GizmoScript(int frame)
    {
        _gtFrame++;
        Rect vp = SceneViewport;
        if (vp.width < 32) return;
        void Next(int phase) { _gtPhase = phase; _gtFrame = 0; }
        if (_cgMode) { CgTick(); return; }

        switch (_gtPhase)
        {
            case 0: // ---- setup: move test on a non-animated object
                {
                    if (Input.LeftDown) break;
                    if (_gtFrame < 4) break;
                    var go = Scene.Find("Ball Gold");
                    if (go == null) { Next(99); break; }
                    Select(go); Tool = 0; PivotCenter = true; LocalSpace = false;
                    _gtTargetName = "Ball Gold"; _gtTool = 0; _gtStartPos = go.Transform.Position;
                    Next(1);
                    break;
                }
            case 1: // position mouse over the X axis handle
                if (_gtFrame < 2) break;
                {
                    if (!GizmoController.GetAxisScreenPoint(this, vp, 0, 0.55f, out var hs)) { Next(99); break; }
                    _gtMouse = hs; Input.SetMouse(hs); Next(2);
                }
                break;
            case 2: // hover verified; press and start dragging
                if (_gtFrame < 2) break;
                GtCheck(GizmoController.Hovering, "hover detected on move X axis handle");
                GizmoController.GetAxisScreenPoint(this, vp, 0, 0.55f, out var h0);
                GizmoController.GetAxisScreenPoint(this, vp, 0, 0.85f, out var h1);
                _gtDir = h1 - h0;
                if (_gtDir.sqrMagnitude < 1e-4f) _gtDir = new Vector2(1, 0);
                _gtDir = _gtDir.normalized;
                _gtMouse = h0; Input.SetMouse(h0); Input.MouseDown(0);
                Next(3);
                break;
            case 3:
                _gtMouse += _gtDir * 7f; Input.SetMouse(_gtMouse);
                if (_gtFrame >= 9) Next(4);
                break;
            case 4:
                Input.MouseUp(0); Next(5); break;
            case 5:
                if (_gtFrame < 3) break;
                {
                    var go = Scene.Find(_gtTargetName);
                    Vector3 d = go != null ? go.Transform.Position - _gtStartPos : Vector3.zero;
                    GtCheck(go != null && d.x > 0.15f && MathF.Abs(d.y) < 0.05f && MathF.Abs(d.z) < 0.05f, $"Move {_gtTargetName} along +X (dx={d.x:F2})");
                    GtCheck(Undo.CanUndo && Undo.UndoLabel.StartsWith("Move"), "undo step recorded: " + Undo.UndoLabel);
                    UndoAction();
                    var back = Scene.Find(_gtTargetName);
                    GtCheck(back != null && (back.Transform.Position - _gtStartPos).magnitude < 0.02f, "undo restores moved position");
                    _gtTargetName = "Hero Torus"; _gtTool = 1; Next(10);
                }
                break;

            // ---- animated target: move along Y should pause the preview instead of snapping back
            case 10:
                {
                    var hero = Scene.Find("Hero Torus");
                    if (hero == null) { Next(99); break; }
                    Select(hero); OpenAnimationPanelFor(hero); Tool = 0; PivotCenter = true; LocalSpace = false;
                    if (AnimClip == null) { Next(99); break; }
                    AnimPlaying = false; AnimTime = 1.3f; // static preview pose so the handle position is deterministic
                    if (_gtFrame < 3) break;
                    _gtStartPos = hero.Transform.Position;
                    if (!GizmoController.GetAxisScreenPoint(this, vp, 1, 0.55f, out var hs)) { Next(99); break; }
                    _gtMouse = hs; Input.SetMouse(hs); Next(11);
                }
                break;
            case 11:
                if (_gtFrame < 2) break;
                GtCheck(GizmoController.Hovering, "hover on Y axis handle of animated object");
                GizmoController.GetAxisScreenPoint(this, vp, 1, 0.55f, out var y0);
                GizmoController.GetAxisScreenPoint(this, vp, 1, 0.85f, out var y1);
                _gtDir = y1 - y0;
                if (_gtDir.sqrMagnitude < 1e-4f) _gtDir = new Vector2(0, -1);
                _gtDir = _gtDir.normalized;
                _gtMouse = y0; Input.SetMouse(y0); Input.MouseDown(0);
                Next(12);
                break;
            case 12:
                _gtMouse += _gtDir * 6f; Input.SetMouse(_gtMouse);
                if (_gtFrame >= 9) Next(13);
                break;
            case 13:
                Input.MouseUp(0); Next(14); break;
            case 14:
                if (_gtFrame < 8) break; // stay idle several frames: the preview must NOT overwrite the edit
                {
                    var go = Scene.Find("Hero Torus");
                    Vector3 d = go != null ? go.Transform.Position - _gtStartPos : Vector3.zero;
                    GtCheck(go != null && MathF.Abs(d.y) > 0.25f && MathF.Abs(d.x) < 0.1f, $"Move animated Hero Torus along Y (dy={d.y:F2})");
                    GtCheck(AnimPreviewPaused, "animation preview paused while editing animated object");
                    GtCheck(Undo.CanUndo && Undo.UndoLabel.StartsWith("Move"), "undo recorded for animated move: " + Undo.UndoLabel);
                    UndoAction();
                    var back = Scene.Find("Hero Torus");
                    GtCheck(back != null && (back.Transform.Position - _gtStartPos).magnitude < 0.08f, "undo restores animated transform");
                    _gtTargetName = "Ball Red Paint"; _gtTool = 2; Next(20);
                }
                break;

            // ---- scale test on X axis
            case 20:
                if (Input.LeftDown) break;
                {
                    var go = Scene.Find(_gtTargetName);
                    if (go == null) { Next(99); break; }
                    Select(go); Tool = 2; PivotCenter = true; LocalSpace = false;
                    _gtStartScale = go.Transform.LocalScale;
                    if (_gtFrame < 3) break;
                    if (!GizmoController.GetAxisScreenPoint(this, vp, 0, 0.55f, out var hs)) { Next(99); break; }
                    _gtMouse = hs; Input.SetMouse(hs); Next(21);
                }
                break;
            case 21:
                if (_gtFrame < 2) break;
                GtCheck(GizmoController.Hovering, "hover on scale X handle");
                GizmoController.GetAxisScreenPoint(this, vp, 0, 0.55f, out var s0);
                GizmoController.GetAxisScreenPoint(this, vp, 0, 0.85f, out var s1);
                _gtDir = (s1 - s0).normalized;
                _gtMouse = s0; Input.SetMouse(s0); Input.MouseDown(0);
                Next(22);
                break;
            case 22:
                _gtMouse += _gtDir * 8f; Input.SetMouse(_gtMouse);
                if (_gtFrame >= 8) Next(23);
                break;
            case 23:
                Input.MouseUp(0); Next(24); break;
            case 24:
                if (_gtFrame < 3) break;
                {
                    var go = Scene.Find(_gtTargetName);
                    float ratio = go != null ? go.Transform.LocalScale.x / _gtStartScale.x : 1f;
                    GtCheck(go != null && ratio > 1.15f && MathF.Abs(go.Transform.LocalScale.y - _gtStartScale.y) < 0.02f, $"Scale X increased (ratio={ratio:F2})");
                    UndoAction();
                    var back = Scene.Find(_gtTargetName);
                    GtCheck(back != null && MathF.Abs(back.Transform.LocalScale.x - _gtStartScale.x) < 0.02f, "undo restores scale");
                    _gtTargetName = "Ball Chrome"; _gtTool = 3; Next(30);
                }
                break;

            // ---- rotate test on Y ring
            case 30:
                if (Input.LeftDown) break;
                {
                    var go = Scene.Find(_gtTargetName);
                    if (go == null) { Next(99); break; }
                    Select(go); Tool = 1; PivotCenter = true; LocalSpace = false;
                    _gtStartRot = go.Transform.Rotation;
                    if (_gtFrame < 3) break;
                    if (!GizmoController.GetRingScreenPoint(this, vp, 1, 0.4f, out var rs)) { Next(99); break; }
                    _gtMouse = rs; Input.SetMouse(rs); Next(31);
                }
                break;
            case 31:
                if (_gtFrame < 2) break;
                GtCheck(GizmoController.Hovering, "hover on rotate Y ring");
                GizmoController.GetRingScreenPoint(this, vp, 1, 0.4f, out var r0);
                _gtMouse = r0; Input.SetMouse(r0); Input.MouseDown(0);
                Next(32);
                break;
            case 32:
                _gtMouse += new Vector2(9f, 0f); Input.SetMouse(_gtMouse);
                if (_gtFrame >= 9) Next(33);
                break;
            case 33:
                Input.MouseUp(0); Next(34); break;
            case 34:
                if (_gtFrame < 3) break;
                {
                    var go = Scene.Find(_gtTargetName);
                    float ang = go != null ? Quaternion.Angle(_gtStartRot, go.Transform.Rotation) : 0f;
                    GtCheck(go != null && ang > 5f, $"Rotate around Y ring (angle={ang:F1} deg)");
                    UndoAction();
                    var back = Scene.Find(_gtTargetName);
                    float ang2 = back != null ? Quaternion.Angle(_gtStartRot, back.Transform.Rotation) : 99f;
                    GtCheck(back != null && ang2 < 1f, "undo restores rotation");
                    Next(40);
                }
                break;

            // ---- scene click picking (verifies perspective-correct mouse ray unprojection)
            case 40:
                {
                    if (Input.LeftDown) break;
                    var target = Scene.Find("Ball Red Paint");
                    if (target == null) { Next(99); break; }
                    _gtTargetName = "Ball Red Paint";
                    var cam = SceneCam;
                    Matrix4x4 vpM = cam.GetViewProjection(vp.width / MathF.Max(1f, vp.height));
                    Vector4 clip = vpM.MultiplyPoint4(target.Transform.Position, 1f);
                    Vector2 sp = new(vp.x + (clip.x / clip.w * 0.5f + 0.5f) * vp.width, vp.y + (0.5f - clip.y / clip.w * 0.5f) * vp.height);
                    Input.SetMouse(sp);
                    Next(41);
                }
                break;
            case 41:
                if (_gtFrame < 2) break;
                Input.MouseDown(0);
                Next(42);
                break;
            case 42:
                Input.MouseUp(0);
                Next(43);
                break;
            case 43:
                if (_gtFrame < 2) break;
                GtCheck(SelectedObject != null && SelectedObject.Name == "Ball Red Paint", "scene click picking selects the projected object (got " + (SelectedObject?.Name ?? "null") + ")");
                Next(44);
                break;

            // ---- component gizmos (camera / light / collider handles + icon picking): sequential step queue
            case 44:
                GizmoController.Cancel();
                Tool = 0; PivotCenter = true; LocalSpace = false;
                BuildComponentGizmoSteps();
                _cgMode = true; _cgFrame = 0;
                break;

            case 99:
                if (_gtFrame < 2) break;
                Debug.Log(_gtFails == 0 ? "GIZMOTEST RESULT: PASS" : $"GIZMOTEST RESULT: FAIL ({_gtFails})");
                _window.Close(); // keep _gizmoTest set so the Closing handler skips SaveLayout()
                break;
        }
    }

    // ================================================================== component gizmo tests (step queue)
    bool _cgMode; int _cgFrame; GameObject _gtIconTarget;
    readonly Queue<Func<int, bool>> _cgSteps = new();

    void CgTick()
    {
        if (_cgSteps.Count == 0)
        {
            Debug.Log(_gtFails == 0 ? "GIZMOTEST RESULT: PASS" : $"GIZMOTEST RESULT: FAIL ({_gtFails})");
            _window.Close();
            return;
        }
        var step = _cgSteps.Peek();
        bool done = step(_cgFrame++);
        if (done) { _cgSteps.Dequeue(); _cgFrame = 0; }
    }

    void BuildComponentGizmoSteps()
    {
        void Add(Func<int, bool> step) => _cgSteps.Enqueue(step);
        void AddWait(int frames) => Add(f => f + 1 >= frames);
        void AddDo(Action a) => Add(f => { a(); return true; });
        Vector3 FaceWorld(GameObject go, Vector3 local) => go.Transform.LocalToWorldMatrix.MultiplyPoint3x4(local);

        // Moves the mouse onto a handle, verifies hover, drags it along its world drag axis and then runs verify().
        void AddHandleDrag(string name, string key, float pxPerFrame, int dragFrames, Action verify)
        {
            Vector2 dir = new(0, -1); bool skip = false;
            Add(f =>
            {
                Rect vp = SceneViewport;
                bool hasP = ComponentGizmos.TryGetHandleScreenPoint(this, vp, key, out var sp);
                bool hasA = ComponentGizmos.TryGetHandleAxis(this, vp, key, out var ao, out var ad);
                if (!hasP || !hasA) { GtCheck(false, $"{name}: handle '{key}' available for drag"); skip = true; return true; }
                Vector2 s0 = Panels.ProjectWorldToScreen(this, ao, out _);
                Vector2 s1 = Panels.ProjectWorldToScreen(this, ao + ad * 0.5f, out _);
                Vector2 d = s1 - s0;
                dir = d.sqrMagnitude > 1e-4f ? d.normalized : new Vector2(0, -1);
                Input.SetMouse(sp);
                return true;
            });
            Add(f =>
            {
                if (skip) return true;
                string hid = ComponentGizmos.HoveredHandleId ?? "";
                bool hovered = ComponentGizmos.Hovering && ComponentGizmos.HoveredHandleKey == key;
                GtCheck(hovered, $"{name}: hover detected on '{key}' handle (hovered={hid})");
                if (!hovered) { skip = true; return true; }
                Input.MouseDown(0);
                return true;
            });
            Vector2 mouse = Vector2.zero;
            Add(f => { if (skip) return true; mouse = Input.MousePos + dir * pxPerFrame; Input.SetMouse(mouse); return f + 1 >= dragFrames; });
            Add(f => { if (!skip) Input.MouseUp(0); return true; });
            Add(f => { if (skip) return true; if (f + 1 < 2) return false; verify(); return true; });
        }

        // ---------------------------------------------------------------- A. BoxCollider face handle (Physics Crate)
        Vector3 boxSize0 = default, boxCenter0 = default, boxMinusFace0 = default;
        AddDo(() => { SceneGizmos = true; ResetSceneCamera(new Vector3(-1.0f, 3.6f, -2.2f), -7f, 6f, 5.5f); Select(Scene.Find("Physics Crate")); });
        AddWait(3);
        Add(f =>
        {
            var go = Scene.Find("Physics Crate"); var bc = go?.GetComponent<BoxCollider>();
            if (bc == null) { GtCheck(false, "box: Physics Crate has a BoxCollider"); return true; }
            boxSize0 = bc.Size; boxCenter0 = bc.Center;
            boxMinusFace0 = FaceWorld(go, bc.Center - new Vector3(bc.Size.x * 0.5f, 0f, 0f));
            var keys = ComponentGizmos.CurrentHandleKeys(this, SceneViewport);
            GtCheck(keys.Contains("box.x+") && keys.Contains("box.x-") && keys.Contains("box.y+") && keys.Contains("box.y-") && keys.Contains("box.z+") && keys.Contains("box.z-"),
                "box: all six face handles available (" + string.Join(",", keys) + ")");
            return true;
        });
        AddHandleDrag("box +X face", "box.x+", 9f, 6, () =>
        {
            var go = Scene.Find("Physics Crate"); var bc = go.GetComponent<BoxCollider>();
            float dSize = bc.Size.x - boxSize0.x;
            GtCheck(dSize > 0.15f, $"box: dragging +X face grows Size.x (dx={dSize:F3})");
            GtCheck(MathF.Abs((bc.Center.x - boxCenter0.x) - dSize * 0.5f) < 2e-3f, $"box: Center.x moves by half the size delta (dc={bc.Center.x - boxCenter0.x:F3})");
            Vector3 minusFace = FaceWorld(go, bc.Center - new Vector3(bc.Size.x * 0.5f, 0f, 0f));
            GtCheck((minusFace - boxMinusFace0).magnitude < 2e-3f, $"box: opposite (-X) face stays fixed (moved={(minusFace - boxMinusFace0).magnitude:F4})");
            GtCheck(Undo.CanUndo && Undo.UndoLabel == "Edit Collider Size", "box: undo step recorded (" + Undo.UndoLabel + ")");
            UndoAction();
            var back = Scene.Find("Physics Crate")?.GetComponent<BoxCollider>();
            GtCheck(back != null && (back.Size - boxSize0).magnitude < 2e-3f && (back.Center - boxCenter0).magnitude < 2e-3f, "box: undo restores collider size & center");
        });

        // ---------------------------------------------------------------- B. SphereCollider radius handle (Ball Gold)
        float sphR0 = 0f;
        AddDo(() => { ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f); Select(Scene.Find("Ball Gold")); });
        AddWait(3);
        Add(f =>
        {
            var sc = Scene.Find("Ball Gold")?.GetComponent<SphereCollider>();
            if (sc == null) { GtCheck(false, "sphere: Ball Gold has a SphereCollider"); return true; }
            sphR0 = sc.Radius;
            var keys = ComponentGizmos.CurrentHandleKeys(this, SceneViewport);
            GtCheck(keys.Contains("radius"), "sphere: radius handle available (" + string.Join(",", keys) + ")");
            return true;
        });
        AddHandleDrag("sphere radius", "radius", 6f, 6, () =>
        {
            var sc = Scene.Find("Ball Gold")?.GetComponent<SphereCollider>();
            GtCheck(sc != null && sc.Radius > sphR0 + 0.05f, $"sphere: dragging radius handle grows Radius ({sphR0:F3} -> {sc?.Radius:F3})");
            UndoAction();
            var back = Scene.Find("Ball Gold")?.GetComponent<SphereCollider>();
            GtCheck(back != null && MathF.Abs(back.Radius - sphR0) < 2e-3f, "sphere: undo restores radius");
        });

        // ---------------------------------------------------------------- C. CapsuleCollider radius + height handles (added to Hero Torus, then undone)
        float capH0 = 0f, capR0 = 0f; Vector3 capC0 = default, capBottom0 = default;
        AddDo(() => { ResetSceneCamera(new Vector3(0f, 1.7f, 1.4f), -7f, 12f, 9.0f); Select(Scene.Find("Hero Torus")); AddComponentByTypeName("Capsule Collider"); });
        AddWait(3);
        Add(f =>
        {
            var go = Scene.Find("Hero Torus"); var cc = go?.GetComponent<CapsuleCollider>();
            if (cc == null) { GtCheck(false, "capsule: CapsuleCollider added to Hero Torus"); return true; }
            capH0 = cc.Height; capR0 = cc.Radius; capC0 = cc.Center;
            capBottom0 = FaceWorld(go, cc.Center - new Vector3(0f, cc.Height * 0.5f, 0f));
            var keys = ComponentGizmos.CurrentHandleKeys(this, SceneViewport);
            GtCheck(keys.Contains("radius") && keys.Contains("height"), "capsule: radius + height handles available (" + string.Join(",", keys) + ")");
            return true;
        });
        AddHandleDrag("capsule height", "height", 7f, 6, () =>
        {
            var go = Scene.Find("Hero Torus"); var cc = go.GetComponent<CapsuleCollider>();
            float dh = cc.Height - capH0;
            GtCheck(dh > 0.15f, $"capsule: dragging height handle grows Height (dh={dh:F3})");
            GtCheck(MathF.Abs((cc.Center.y - capC0.y) - dh * 0.5f) < 2e-3f, $"capsule: Center moves by half the height delta (dc={cc.Center.y - capC0.y:F3})");
            Vector3 bottom1 = FaceWorld(go, cc.Center - new Vector3(0f, cc.Height * 0.5f, 0f));
            GtCheck((bottom1 - capBottom0).magnitude < 2e-3f, $"capsule: bottom cap stays fixed (moved={(bottom1 - capBottom0).magnitude:F4})");
            UndoAction();
            var back = Scene.Find("Hero Torus")?.GetComponent<CapsuleCollider>();
            GtCheck(back != null && MathF.Abs(back.Height - capH0) < 2e-3f && MathF.Abs(back.Center.y - capC0.y) < 2e-3f, "capsule: undo restores height & center");
        });
        AddDo(() => UndoAction()); // removes the capsule added for the test
        Add(f => { if (f == 0) return false; var cc = Scene.Find("Hero Torus")?.GetComponent<CapsuleCollider>(); GtCheck(cc == null, "capsule: second undo removes the added Capsule Collider"); return true; });

        // ---------------------------------------------------------------- D. Point light range handle (Amber Point Light)
        float plRange0 = 0f;
        AddDo(() => { ResetSceneCamera(new Vector3(-5.4f, 1.3f, -2.8f), -20f, 14f, 8.0f); Select(Scene.Find("Amber Point Light")); });
        AddWait(3);
        Add(f =>
        {
            var l = Scene.Find("Amber Point Light")?.GetComponent<Light>();
            if (l == null) { GtCheck(false, "point light: Amber Point Light exists"); return true; }
            plRange0 = l.Range;
            var keys = ComponentGizmos.CurrentHandleKeys(this, SceneViewport);
            GtCheck(keys.Contains("light.range"), "point light: range handle available (" + string.Join(",", keys) + ")");
            return true;
        });
        AddHandleDrag("point range", "light.range", 6f, 6, () =>
        {
            var l = Scene.Find("Amber Point Light")?.GetComponent<Light>();
            GtCheck(l != null && l.Range > plRange0 + 0.1f, $"point light: dragging range handle grows Range ({plRange0:F2} -> {l?.Range:F2})");
            UndoAction();
            var back = Scene.Find("Amber Point Light")?.GetComponent<Light>();
            GtCheck(back != null && MathF.Abs(back.Range - plRange0) < 2e-3f, "point light: undo restores range");
        });

        // ---------------------------------------------------------------- E. Spot light handles: outer angle, inner angle, range (Hero Spot)
        float spRange0 = 0f, spOuter0 = 0f, spInner0 = 0f;
        AddDo(() => { ResetSceneCamera(new Vector3(0.3f, 4.0f, -1.0f), -7f, 16f, 11.0f); Select(Scene.Find("Hero Spot")); });
        AddWait(3);
        Add(f =>
        {
            var l = Scene.Find("Hero Spot")?.GetComponent<Light>();
            if (l == null) { GtCheck(false, "spot light: Hero Spot exists"); return true; }
            spRange0 = l.Range; spOuter0 = l.SpotAngle; spInner0 = l.InnerSpotAngle;
            var keys = ComponentGizmos.CurrentHandleKeys(this, SceneViewport);
            GtCheck(keys.Contains("light.range") && keys.Contains("light.spot") && keys.Contains("light.inner"),
                "spot light: range + outer/inner angle handles available (" + string.Join(",", keys) + ")");
            return true;
        });
        AddHandleDrag("spot outer", "light.spot", 5f, 6, () =>
        {
            var l = Scene.Find("Hero Spot")?.GetComponent<Light>();
            GtCheck(l != null && l.SpotAngle > spOuter0 + 0.3f, $"spot light: dragging outer angle handle grows SpotAngle ({spOuter0:F1} -> {l?.SpotAngle:F1})");
            GtCheck(l != null && l.InnerSpotAngle <= l.SpotAngle + 1e-3f, "spot light: InnerSpotAngle stays <= SpotAngle");
            UndoAction();
            var back = Scene.Find("Hero Spot")?.GetComponent<Light>();
            GtCheck(back != null && MathF.Abs(back.SpotAngle - spOuter0) < 2e-2f, "spot light: undo restores SpotAngle");
        });
        AddHandleDrag("spot inner", "light.inner", 4f, 6, () =>
        {
            var l = Scene.Find("Hero Spot")?.GetComponent<Light>();
            GtCheck(l != null && l.InnerSpotAngle > spInner0 + 0.2f, $"spot light: dragging inner angle handle grows InnerSpotAngle ({spInner0:F1} -> {l?.InnerSpotAngle:F1})");
            UndoAction();
            var back = Scene.Find("Hero Spot")?.GetComponent<Light>();
            GtCheck(back != null && MathF.Abs(back.InnerSpotAngle - spInner0) < 2e-2f, "spot light: undo restores InnerSpotAngle");
        });
        AddHandleDrag("spot range", "light.range", 5f, 6, () =>
        {
            var l = Scene.Find("Hero Spot")?.GetComponent<Light>();
            GtCheck(l != null && l.Range > spRange0 + 0.1f, $"spot light: dragging range handle grows Range ({spRange0:F1} -> {l?.Range:F1})");
            UndoAction();
            var back = Scene.Find("Hero Spot")?.GetComponent<Light>();
            GtCheck(back != null && MathF.Abs(back.Range - spRange0) < 2e-2f, "spot light: undo restores Range");
        });

        // ---------------------------------------------------------------- F. Camera handles: FOV + far clip (Main Camera, seen from the side)
        float camFov0 = 0f, camFar0 = 0f;
        AddDo(() => { ResetSceneCamera(new Vector3(0f, 2.4f, -2.0f), 62f, 14f, 17f); Select(Scene.MainCamera?.GameObject); });
        AddWait(3);
        Add(f =>
        {
            var c = Scene.MainCamera;
            if (c == null) { GtCheck(false, "camera: Main Camera exists"); return true; }
            camFov0 = c.FieldOfView; camFar0 = c.FarClipPlane;
            var keys = ComponentGizmos.CurrentHandleKeys(this, SceneViewport);
            GtCheck(keys.Contains("cam.fov") && keys.Contains("cam.far"), "camera: FOV + far-clip handles available (" + string.Join(",", keys) + ")");
            return true;
        });
        AddHandleDrag("camera FOV", "cam.fov", 5f, 6, () =>
        {
            var c = Scene.MainCamera;
            GtCheck(c != null && c.FieldOfView > camFov0 + 0.5f && c.FieldOfView <= 150f, $"camera: dragging FOV handle changes FieldOfView ({camFov0:F1} -> {c?.FieldOfView:F1})");
            UndoAction();
            var back = Scene.MainCamera;
            GtCheck(back != null && MathF.Abs(back.FieldOfView - camFov0) < 2e-2f, "camera: undo restores FieldOfView");
        });
        AddHandleDrag("camera far", "cam.far", 5f, 6, () =>
        {
            var c = Scene.MainCamera;
            GtCheck(c != null && c.FarClipPlane > camFar0 + 0.5f, $"camera: dragging far handle changes FarClipPlane ({camFar0:F1} -> {c?.FarClipPlane:F1})");
            UndoAction();
            var back = Scene.MainCamera;
            GtCheck(back != null && MathF.Abs(back.FarClipPlane - camFar0) < 2e-2f, "camera: undo restores FarClipPlane");
        });

        // ---------------------------------------------------------------- G. icon click picks the camera / light GameObject
        AddDo(() => { ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f); Deselect(); _gtIconTarget = null; });
        AddWait(4);
        Add(f =>
        {
            Rect vp = SceneViewport;
            foreach (var l in Scene.FindComponents<Light>())
            {
                if (!l.Enabled || !l.GameObject.ActiveInHierarchy) continue;
                if (ComponentGizmos.TryGetIconScreenPoint(l.GameObject, out var p) && vp.Contains(p)) { _gtIconTarget = l.GameObject; Input.SetMouse(p); return true; }
            }
            var cam = Scene.MainCamera;
            if (cam != null && ComponentGizmos.TryGetIconScreenPoint(cam.GameObject, out var cp) && vp.Contains(cp)) { _gtIconTarget = cam.GameObject; Input.SetMouse(cp); return true; }
            GtCheck(false, "icons: a camera/light icon is visible in the Scene view");
            return true;
        });
        Add(f => { if (_gtIconTarget == null) return true; if (f == 0) return false; Input.MouseDown(0); return true; });
        Add(f => { Input.MouseUp(0); return true; });
        Add(f =>
        {
            if (f + 1 < 2) return false;
            if (_gtIconTarget != null) GtCheck(SelectedObject == _gtIconTarget, $"icons: clicking the '{_gtIconTarget.Name}' icon selects it (sel={SelectedObject?.Name ?? "null"})");
            return true;
        });

        // ---------------------------------------------------------------- H. Gizmos toolbar toggle hides handles + icons
        AddDo(() => { ResetSceneCamera(new Vector3(-1.0f, 3.6f, -2.2f), -7f, 6f, 5.5f); SceneGizmos = true; Select(Scene.Find("Physics Crate")); });
        AddWait(3);
        Add(f => { GtCheck(ComponentGizmos.TryGetHandleScreenPoint(this, SceneViewport, "box.x+", out _), "gizmos toggle: box handles present while Gizmos is on"); SceneGizmos = false; return true; });
        Add(f =>
        {
            if (f == 0) return false;
            bool has = ComponentGizmos.TryGetHandleScreenPoint(this, SceneViewport, "box.x+", out _);
            GtCheck(!has && ComponentGizmos.IconCount == 0, $"gizmos toggle: SceneGizmos=false hides handles and icons ({ComponentGizmos.IconCount} icons)");
            SceneGizmos = true;
            return true;
        });
        Add(f =>
        {
            if (f == 0) return false;
            bool has = ComponentGizmos.TryGetHandleScreenPoint(this, SceneViewport, "box.x+", out _);
            GtCheck(has && ComponentGizmos.IconCount > 0, $"gizmos toggle: re-enabling restores handles and {ComponentGizmos.IconCount} icons");
            return true;
        });
    }
}
