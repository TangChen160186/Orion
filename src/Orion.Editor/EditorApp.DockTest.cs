using Orion.Assets;
using Orion.Rendering;
using Orion.UI;
using Silk.NET.Maths;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    // End-to-end regression for the docking system and the scene camera navigation (--dock-test), driven by
    // synthetic mouse gestures through the real frame loop.
    int _dkPhase = -1, _dkFrame, _dkFails;
    string _dkDesc0 = "";

    // gesture engine: one frame = one step
    bool _gkBusy, _gkClick, _gkHold;
    int _gkStep, _gkFrames;
    Vector2 _gkFrom, _gkTo;
    Action _gkAfter;

    public void InitDockTest() { _dkPhase = 0; _dkFrame = 0; _dkFails = 0; _gizmoScript = DockTestScript; }

    void DkCheck(bool cond, string name)
    {
        if (!cond) { _dkFails++; Debug.LogError("DOCKTEST FAIL: " + name); }
        else Debug.Log("DOCKTEST ok: " + name);
    }

    void StartGesture(Vector2 from, Vector2 to, bool click, Action after, bool hold = false, bool allowDoubleClick = false)
    {
        _gkBusy = true; _gkClick = click; _gkStep = 0; _gkFrames = 0; _gkHold = hold;
        _gkFrom = from; _gkTo = to; _gkAfter = after;
        if (!allowDoubleClick) Input.ResetClickHistory(); // synthetic gestures must not merge into accidental double-clicks
        Input.SetMouse(from);
    }
    void StartClick(Vector2 at, Action after, bool allowDoubleClick = false) => StartGesture(at, at, true, after, false, allowDoubleClick);
    void StartDrag(Vector2 from, Vector2 to, Action after) => StartGesture(from, to, false, after);
    void StartDragHold(Vector2 from, Vector2 to, Action after) => StartGesture(from, to, false, after, true);

    bool TickGesture()
    {
        if (!_gkBusy) return false;
        switch (_gkStep)
        {
            case 0: _gkStep = 1; break; // extra hover frame
            case 1: Input.MouseDown(0); _gkStep = 2; _gkFrames = 0; break; // press
            case 2:
                if (_gkClick) { Input.MouseUp(0); _gkStep = 5; }
                else
                {
                    _gkFrames++;
                    Vector2 dir = (_gkTo - _gkFrom);
                    if (dir.sqrMagnitude < 1e-4f) dir = new Vector2(1, 0);
                    dir = dir.normalized;
                    Input.SetMouse(_gkFrom + dir * 10f); // exceed the drag threshold on the first move frame
                    _gkStep = 3; _gkFrames = 0;
                }
                break;
            case 3:
                _gkFrames++;
                {
                    float t = Mathf.Clamp01(_gkFrames / 7f);
                    Vector2 dir = _gkTo - _gkFrom;
                    Vector2 startPt = dir.sqrMagnitude > 100f ? _gkFrom + dir.normalized * 10f : _gkFrom;
                    Input.SetMouse(Vector2.Lerp(startPt, _gkTo, t));
                    if (_gkFrames >= 7) _gkStep = 4;
                }
                break;
            case 4: Input.SetMouse(_gkTo); if (!_gkHold) Input.MouseUp(0); _gkStep = 5; break; // release at target (hold mode keeps the button down)
            case 5: _gkStep = 6; break; // let UI process release
            case 6: _gkStep = 7; break; // let layout recompute
            case 7:
                _gkBusy = false;
                var cb = _gkAfter; _gkAfter = null;
                cb?.Invoke();
                break;
        }
        return true;
    }

    void DockTestScript(int frame)
    {
        if (TickGesture()) return;
        _dkFrame++;
        void Next(int p) { _dkPhase = p; _dkFrame = 0; }
        Rect dock = _rectDock;

        switch (_dkPhase)
        {
            case 0: // ---- setup
                if (_dkFrame < 30) break;
                Dock.ResetDefault();
                Dock.ComputeLayout(dock);
                Input.SetMouse(new Vector2(8, 8));
                Next(1);
                break;

            case 1: // ---- 1. drag Console tab into the Inspector stack (center drop)
                if (_dkFrame < 4) break;
                {
                    if (!Dock.GetTabRect("console", out var ct) || !Dock.GetLeafRectOfTab("inspector", out var ins)) { DkCheck(false, "default layout has console & inspector"); Next(99); break; }
                    var to = new Vector2(ins.center.x, ins.center.y + 10);
                    StartDrag(new Vector2(ct.center.x, ct.center.y), to, () => DkCheck(Dock.SameStack("console", "inspector") && Dock.ContainsPanel("console"), "console dropped as tab into inspector stack"));
                    Next(2);
                }
                break;
            case 2: Next(3); break;

            case 3: // ---- 2. drag Project tab to the left edge of the Scene stack (split)
                if (_dkFrame < 2) break;
                {
                    if (!Dock.GetTabRect("project", out var pt) || !Dock.GetLeafRectOfTab("scene", out var sl)) { DkCheck(false, "project/scene tabs found"); Next(99); break; }
                    var to = new Vector2(sl.x + 6, sl.y + sl.height * 0.5f);
                    StartDrag(new Vector2(pt.center.x, pt.center.y), to, () =>
                    {
                        bool hasP = Dock.GetLeafRectOfTab("project", out var pr);
                        bool hasS = Dock.GetLeafRectOfTab("scene", out var sr);
                        DkCheck(hasP && hasS && !Dock.SameStack("project", "scene") && pr.xMax <= sr.x + 1 && pr.width > 60, $"project split to the left of scene (pr={pr.width:F0} sr={sr.width:F0})");
                    });
                    Next(4);
                }
                break;
            case 4: Next(5); break;

            case 5: // ---- 3. drag Animation tab outside the dock area -> floating window
                if (_dkFrame < 2) break;
                {
                    if (!Dock.GetTabRect("animation", out var at)) { DkCheck(false, "animation tab found"); Next(99); break; }
                    Input.SetMouse(new Vector2(at.center.x, at.center.y));
                    StartDrag(new Vector2(at.center.x, at.center.y), new Vector2(640, 10), () =>
                    {
                        DkCheck(Dock.Floats.Count == 1, $"animation floated (floats={Dock.Floats.Count})");
                        DkCheck(Dock.ContainsPanel("animation"), "animation still exists as floating panel");
                    });
                    Next(6);
                }
                break;
            case 6: Next(7); break;

            case 7: // ---- 4. drag floating window by its title bar
                if (_dkFrame < 3) break;
                {
                    if (Dock.Floats.Count != 1) { DkCheck(false, "float exists for move test"); Next(99); break; }
                    var fr = Dock.Floats[0].Rect;
                    // release over the toolbar (outside the dock area) so the window stays floating instead of docking
                    var grab = new Vector2(fr.x + fr.width * 0.62f, fr.y + 12);
                    var target = new Vector2(grab.x + 60f, 30f);
                    float x0 = fr.x;
                    StartDrag(grab, target, () =>
                    {
                        var nr = Dock.Floats.Count == 1 ? Dock.Floats[0].Rect : default;
                        float expY = dock.y - 4f; // clamped to the top edge of the dock area
                        DkCheck(Dock.Floats.Count == 1 && MathF.Abs(nr.x - (x0 + 60f)) < 26f && MathF.Abs(nr.y - expY) < 2f, $"floating window moved freely by title drag (dx={nr.x - x0:F0}, y={nr.y:F0})");
                    });
                    Next(8);
                }
                break;
            case 8: Next(9); break;

            case 9: // ---- 5. double-click floating title -> docks back
                if (_dkFrame < 3) break;
                {
                    if (Dock.Floats.Count != 1) { DkCheck(false, "float exists for dock-back test"); Next(99); break; }
                    var fr = Dock.Floats[0].Rect;
                    var titlePt = new Vector2(fr.x + fr.width * 0.62f, fr.y + 12);
                    StartClick(titlePt, () =>
                    {
                        StartClick(titlePt, () =>
                        {
                            DkCheck(Dock.Floats.Count == 0, $"double-click title docks float back (floats={Dock.Floats.Count})");
                            DkCheck(Dock.ContainsPanel("animation") && !Dock.Floats.Any(f => f.Stack.Tabs.Contains("animation")), "animation returned to the dock tree");
                        }, allowDoubleClick: true);
                    });
                    Next(10);
                }
                break;
            case 10: Next(11); break;

            case 11: // ---- 6. drag a splitter
                if (_dkFrame < 3) break;
                {
                    Dock.ComputeLayout(dock);
                    int idx = -1;
                    for (int i = 0; i < Dock.SplitterCount; i++)
                    {
                        var h = Dock.GetSplitterHandle(i);
                        if (h.height > h.width && h.height > 80 && h.x > dock.x + 60 && h.x < dock.xMax - 60) { idx = i; break; }
                    }
                    if (idx < 0) { DkCheck(false, "vertical splitter handle found"); Next(99); break; }
                    var handle = Dock.GetSplitterHandle(idx);
                    float x0 = handle.x;
                    var from = new Vector2(handle.center.x, dock.y + dock.height * 0.3f);
                    var to = from + new Vector2(56, 0);
                    StartDrag(from, to, () =>
                    {
                        Dock.ComputeLayout(dock);
                        int ni = -1; float best = float.MaxValue;
                        for (int i = 0; i < Dock.SplitterCount; i++) { var h = Dock.GetSplitterHandle(i); float d = MathF.Abs(h.center.y - dock.center.y) + MathF.Abs(h.x - (x0 + 56)); if (d < best) { best = d; ni = i; } }
                        float nx = ni >= 0 ? Dock.GetSplitterHandle(ni).x : x0;
                        DkCheck(MathF.Abs(nx - (x0 + 56)) < 16f, $"splitter drag resized regions (dx={nx - x0:F0})");
                    });
                    Next(12);
                }
                break;
            case 12: Next(13); break;

            case 13: // ---- 7. dock save / load roundtrip
                {
                    _dkDesc0 = Dock.Describe();
                    var saved = Dock.Save();
                    Dock.ResetDefault();
                    bool different = Dock.Describe() != _dkDesc0;
                    bool ok = Dock.Load(saved);
                    DkCheck(different && ok && Dock.Describe() == _dkDesc0, "dock layout save/load roundtrip");
                    Dock.ResetDefault(); Dock.Activate("scene");
                    Input.SetMouse(new Vector2(8, 8));
                    Next(14);
                }
                break;
            case 14: if (_dkFrame < 4) break; Next(15); break;

            // ---- 8. camera: RMB look in place
            case 15:
                if (_dkFrame < 2) break;
                {
                    ResetSceneCamera(new Vector3(0, 1.35f, 1f), -7f, 12f, 11.2f);
                    _dkYaw0 = -7f; _dkFrames0 = _camFrameState();
                    Input.SetMouse(_dkVpPoint(0.78f, 0.78f));
                    Next(16);
                }
                break;
            case 16:
                if (_dkFrame < 2) break;
                _dkPressMouse = Input.MousePos;
                Input.MouseDown(1); _dkFrames0 = _camFrameState(); Next(17);
                break;
            case 17:
                {
                    Input.SetMouse(_dkVpPoint(0.78f, 0.78f) + new Vector2(8 * (_dkFrame + 1), 2 * (_dkFrame + 1)));
                    if (_dkFrame >= 5) { Next(18); }
                }
                break;
            case 18:
                Input.MouseUp(1); Next(19); break;
            case 19:
                if (_dkFrame < 2) break;
                {
                    var now = _camFrameState();
                    float dx = MathF.Abs(now.pos.x - _dkFrames0.pos.x) + MathF.Abs(now.pos.y - _dkFrames0.pos.y) + MathF.Abs(now.pos.z - _dkFrames0.pos.z);
                    float mouseDx = Input.MousePos.x - _dkPressMouse.x;
                    DkCheck(dx < 0.005f && mouseDx > 20f && (now.yaw - _dkFrames0.yaw) > 6f && MathF.Abs((now.yaw - _dkFrames0.yaw) - mouseDx * 0.22f) < 2.2f, $"RMB drag looks around in place (dyaw={now.yaw - _dkFrames0.yaw:F1}, moved={dx:F3})");
                    Next(20);
                }
                break;

            // ---- 9. camera: Alt+LMB orbit around pivot
            case 20:
                if (_dkFrame < 2) break;
                ResetSceneCamera(new Vector3(0, 1.35f, 1f), -7f, 12f, 11.2f);
                TestHoldAlt = true;
                Input.SetMouse(_dkVpPoint(0.78f, 0.78f));
                Next(21);
                break;
            case 21:
                if (_dkFrame < 2) break;
                Input.MouseDown(0); _dkFrames0 = _camFrameState(); Next(22);
                break;
            case 22:
                {
                    Input.SetMouse(_dkVpPoint(0.78f, 0.78f) + new Vector2(6 * (_dkFrame + 1), 0));
                    if (_dkFrame >= 5) Next(23);
                }
                break;
            case 23:
                Input.MouseUp(0); Next(24); break;
            case 24:
                if (_dkFrame < 2) break;
                {
                    TestHoldAlt = false;
                    var now = _camFrameState();
                    float moved = (now.pos - _dkFrames0.pos).magnitude;
                    float d0 = (Vector3.Distance(_dkFrames0.pos, _dkFrames0.target));
                    float d1 = (Vector3.Distance(now.pos, now.target));
                    DkCheck(MathF.Abs(now.yaw - _dkFrames0.yaw) > 4f && moved > 0.2f && MathF.Abs(d1 - d0) < 0.35f, $"Alt+LMB orbits around pivot (dyaw={now.yaw - _dkFrames0.yaw:F1}, moved={moved:F2}, pivotDist {d0:F2}->{d1:F2})");
                    Next(25);
                }
                break;

            // ---- 10. camera: MMB pan
            case 25:
                if (_dkFrame < 2) break;
                ResetSceneCamera(new Vector3(0, 1.35f, 1f), -7f, 12f, 11.2f);
                Input.SetMouse(_dkVpPoint(0.78f, 0.78f));
                Next(26);
                break;
            case 26:
                if (_dkFrame < 2) break;
                Input.MouseDown(2); _dkFrames0 = _camFrameState(); Next(27);
                break;
            case 27:
                {
                    Input.SetMouse(_dkVpPoint(0.78f, 0.78f) + new Vector2(-7 * (_dkFrame + 1), -3 * (_dkFrame + 1)));
                    if (_dkFrame >= 4) Next(28);
                }
                break;
            case 28:
                Input.MouseUp(2); Next(29); break;
            case 29:
                if (_dkFrame < 2) break;
                {
                    var now = _camFrameState();
                    float moved = (now.pos - _dkFrames0.pos).magnitude;
                    float targetMoved = (now.target - _dkFrames0.target).magnitude;
                    DkCheck(moved > 0.2f && MathF.Abs(moved - targetMoved) < 0.05f, $"MMB pan moves camera+pivot together (moved={moved:F2})");
                    Next(30);
                }
                break;

            // ---- 11. camera: wheel zoom + Hand tool drag pan
            case 30:
                if (_dkFrame < 2) break;
                ResetSceneCamera(new Vector3(0, 1.35f, 1f), -7f, 12f, 11.2f);
                Input.SetMouse(_dkVpPoint(0.78f, 0.78f));
                Next(31);
                break;
            case 31:
                Input.Scroll(2f); Next(32); break;
            case 32:
                if (_dkFrame < 2) break;
                {
                    var now = _camFrameState();
                    DkCheck(now.dist < 11.2f * 0.86f && MathF.Abs(Vector3.Distance(now.pos, now.target) - now.dist) < 0.01f, $"wheel zoom moves toward pivot (dist {now.dist:F2})");
                    Tool = 3;
                    ResetSceneCamera(new Vector3(0, 1.35f, 1f), -7f, 12f, 11.2f);
                    _dkFrames0 = _camFrameState();
                    _dkSel0 = SelectedObject;
                    Input.SetMouse(_dkVpPoint(0.78f, 0.78f));
                    Next(33);
                }
                break;
            case 33:
                if (_dkFrame < 2) break;
                Input.MouseDown(0); Next(34); break;
            case 34:
                {
                    Input.SetMouse(_dkVpPoint(0.78f, 0.78f) + new Vector2(8 * (_dkFrame + 1), 0));
                    if (_dkFrame >= 4) Next(35);
                }
                break;
            case 35:
                Input.MouseUp(0); Next(36); break;
            case 36:
                if (_dkFrame < 2) break;
                {
                    var now = _camFrameState();
                    float moved = (now.pos - _dkFrames0.pos).magnitude;
                    DkCheck(moved > 0.2f && SelectedObject == _dkSel0, $"Hand tool LMB drag pans camera (moved={moved:F2})");
                    Tool = 0;
                    Next(40);
                }
                break;

            // ---- 12. drop indicators, tear-off floating & direction semantics
            case 40: // dragging a tab over its own panel content tears it off into a floating window (the other tab stays docked)
                if (_dkFrame < 3) break;
                {
                    if (!Dock.GetTabRect("scene", out var st) || !Dock.GetLeafRectOfTab("scene", out var sl)) { DkCheck(false, "scene tab & leaf found"); Next(99); break; }
                    int floats0 = Dock.Floats.Count;
                    var target = new Vector2(sl.center.x, sl.center.y);
                    StartDrag(new Vector2(st.center.x, st.center.y), target, () =>
                    {
                        DkCheck(Dock.Floats.Count == floats0 + 1 && Dock.Floats.Any(f => f.Stack.Tabs.Contains("scene")), "dragging a tab over its own panel content tears it off into a floating window");
                        DkCheck(Dock.ContainsPanel("game") && !Dock.SameStack("scene", "game"), "the rest of the tab stack stays docked");
                        DkCheck(Dock.TryGetPanelContentRect("scene", out _), "the torn-off panel exposes a floating content rect");
                    });
                    Next(41);
                }
                break;
            case 41:
                if (_dkFrame < 2) break;
                Dock.ResetDefault();
                Next(42);
                break;

            case 42: // split direction: drop Project on Scene's RIGHT half -> lands on the right, split 50/50
                if (_dkFrame < 3) break;
                {
                    if (!Dock.GetTabRect("project", out var pt) || !Dock.GetLeafRectOfTab("scene", out var sl)) { DkCheck(false, "project tab & scene leaf found"); Next(99); break; }
                    var target = new Vector2(sl.x + sl.width * 0.82f, sl.center.y);
                    StartDrag(new Vector2(pt.center.x, pt.center.y), target, () =>
                    {
                        bool okP = Dock.GetLeafRectOfTab("project", out var pr);
                        bool okS = Dock.GetLeafRectOfTab("scene", out var sr);
                        bool okG = Dock.GetLeafRectOfTab("game", out var gr);
                        DkCheck(okP && okS && !Dock.SameStack("project", "scene") && pr.x >= sr.xMax - 1 && MathF.Abs(pr.width - sr.width) < 40f, $"project lands on the RIGHT half like the indicator (pr={pr.width:F0} sr={sr.width:F0})");
                        DkCheck(okG && Dock.SameStack("game", "scene") && MathF.Abs(gr.x - sr.x) < 2f, "existing scene/game tabs stay together on the left");
                    });
                    Next(43);
                }
                break;
            case 43: Next(44); break;

            case 44: // float Console and drag the floating window onto the Hierarchy panel centre -> docks as a tab
                if (_dkFrame < 3) break;
                {
                    Dock.ResetDefault(); Dock.ComputeLayout(dock);
                    if (!Dock.GetTabRect("console", out var ct)) { DkCheck(false, "console tab found for float"); Next(99); break; }
                    StartDrag(new Vector2(ct.center.x, ct.center.y), new Vector2(640, 10), () => DkCheck(Dock.Floats.Count == 1, "console floated for drag-dock test"));
                    Next(45);
                }
                break;
            case 45: Next(46); break;

            case 46:
                if (_dkFrame < 3) break;
                {
                    if (Dock.Floats.Count != 1)
                    {
                        if (_dkFrame == 3) { Dock.GetLeafRectOfTab("hierarchy", out _); }
                        if (_dkFrame < 4) break;
                    }
                    if (Dock.Floats.Count != 1 || !Dock.GetLeafRectOfTab("hierarchy", out var hl)) { DkCheck(false, "floating window for dock-drag test"); Next(99); break; }
                    var fr = Dock.Floats[0].Rect;
                    var grab = new Vector2(fr.x + fr.width * 0.62f, fr.y + 12);
                    StartDrag(grab, new Vector2(hl.center.x, hl.center.y), () =>
                        DkCheck(Dock.Floats.Count == 0 && Dock.SameStack("console", "hierarchy"), "dragging a floating window over a panel docks it as a tab"));
                    Next(47);
                }
                break;
            case 47: Next(48); break;
            case 48: Dock.ResetDefault(); Next(49); break;

            // ---- 13. VS-style dock compass buttons: hold a drag over a panel, aim at the compass "Bottom" button and release
            case 49:
                if (_dkFrame < 3) break;
                {
                    Dock.ResetDefault(); Dock.ComputeLayout(dock);
                    if (_dkFrame < 5) break;
                    if (!Dock.GetTabRect("project", out var pt) || !Dock.GetLeafRectOfTab("scene", out var sl)) { DkCheck(false, "project tab & scene leaf found for compass test"); Next(99); break; }
                    StartDragHold(new Vector2(pt.center.x, pt.center.y), new Vector2(sl.center.x, sl.center.y), () =>
                    {
                        DkCheck(Dock.DraggingTab && Dock.GuideVisible, "dock compass appears while dragging over a target panel");
                    });
                    Next(50);
                }
                break;
            case 50:
                if (_dkFrame < 2) break;
                {
                    if (!Dock.TryGetGuideButtonCenter(5, out var bc)) { DkCheck(false, "compass Bottom button available"); Input.MouseUp(0); Next(99); break; }
                    Input.SetMouse(bc);
                    Next(51);
                }
                break;
            case 51:
                Input.MouseUp(0); Next(52); break;
            case 52:
                if (_dkFrame < 3) break;
                {
                    bool okP = Dock.GetLeafRectOfTab("project", out var pr);
                    bool okS = Dock.GetLeafRectOfTab("scene", out var sr);
                    DkCheck(okP && okS && !Dock.SameStack("project", "scene") && pr.y >= sr.yMax - 1 && MathF.Abs(pr.width - sr.width) < 2f, $"compass Bottom button docks project below scene (pr.y={pr.y:F0} sr.yMax={sr.yMax:F0})");
                    Dock.ResetDefault();
                    Next(53);
                }
                break;

            // ---- 14. maximized Animation panel: its tab can still be dragged out into a floating window
            case 53:
                if (_dkFrame < 4) break;
                {
                    Dock.ResetDefault(); Dock.ComputeLayout(dock);
                    Dock.Maximize("animation");
                    Input.SetMouse(new Vector2(8, 8));
                    Next(54);
                }
                break;
            case 54:
                if (_dkFrame < 5) break;
                {
                    if (!Dock.GetTabRect("animation", out var at)) { DkCheck(false, "maximized animation tab rect found"); Next(99); break; }
                    var grab = new Vector2(at.center.x, at.center.y);
                    var target = new Vector2(520, 10); // outside the dock area (toolbar) -> floats
                    bool wasMax = Dock.Maximized == "animation";
                    StartDrag(grab, target, () =>
                    {
                        DkCheck(wasMax, "animation editor opens maximized");
                        DkCheck(Dock.Maximized == null, "dragging the maximized panel's tab restores the dock layout");
                        DkCheck(Dock.Floats.Count == 1 && Dock.Floats[0].Stack.Tabs.Contains("animation"), "dragging the maximized animation tab out floats it");
                        DkCheck(Dock.TryGetPanelContentRect("animation", out _), "the floating animation panel still renders through its content rect");
                    });
                    Next(55);
                }
                break;

            // ---- 15. floating tab context menu: Dock brings it back
            case 55:
                if (_dkFrame < 4) break;
                {
                    if (Dock.Floats.Count != 1 || !Dock.GetTabRect("animation", out var ft)) { DkCheck(false, "floating animation tab found"); Next(99); break; }
                    Input.SetMouse(ft.center);
                    Next(56);
                }
                break;
            case 56: Input.MouseDown(1); Next(57); break;
            case 57: Input.MouseUp(1); Next(58); break;
            case 58:
                if (_dkFrame < 3) break;
                {
                    DkCheck(Gui.PopupOpen && DockManager.TryGetTabMenuItemRect("dockmenu/dock", out _), "right-clicking a floating tab opens the Dock menu");
                    if (!DockManager.TryGetTabMenuItemRect("dockmenu/dock", out var di)) { Next(99); break; }
                    Input.SetMouse(di.center);
                    Next(59);
                }
                break;
            case 59:
                if (_dkFrame < 1) break;
                Input.MouseDown(0); Next(60); break;
            case 60: Input.MouseUp(0); Next(61); break;
            case 61:
                if (_dkFrame < 4) break;
                {
                    DkCheck(!Gui.PopupOpen, "the tab menu closes after picking Dock");
                    DkCheck(Dock.Floats.Count == 0 && Dock.ContainsPanel("animation"), "the Dock menu item docks the floating animation panel back");
                    Input.SetMouse(new Vector2(8, 8));
                    Next(62);
                }
                break;

            // ---- 16. Shader Graph editor (opened maximized): tab context menu "Float" and drag-out out of the maximized stack
            case 62:
                if (_dkFrame < 4) break;
                {
                    Dock.ResetDefault();
                    var sg = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Shader && e.Extension == ".shadergraph");
                    if (sg == null) { DkCheck(false, "shader graph asset available"); Next(99); break; }
                    OpenShaderGraph(sg);
                    Input.SetMouse(new Vector2(8, 8));
                    Next(63);
                }
                break;
            case 63:
                if (_dkFrame < 5) break;
                {
                    DkCheck(Dock.ContainsPanel("shadergraph") && Dock.IsVisibleActive("shadergraph") && Dock.Maximized == null,
                        "opening the Shader Graph editor docks it like the other panels (not maximized)");
                    bool compact = Dock.TryGetPanelContentRect("shadergraph", out var sgr) && _rectDock.width > 10 && sgr.width < _rectDock.width - 40f && sgr.height < _rectDock.height - 40f;
                    DkCheck(compact, "the Shader Graph editor opens inside its dock region instead of filling the whole editor");
                    Dock.Maximize("shadergraph"); // manual maximize (double-click tab / tab menu) for the float-from-maximized test
                    if (!Dock.GetTabRect("shadergraph", out var at)) { DkCheck(false, "maximized shadergraph tab rect found"); Next(99); break; }
                    Input.SetMouse(at.center);
                    Next(64);
                }
                break;
            case 64: Input.MouseDown(1); Next(65); break;
            case 65: Input.MouseUp(1); Next(66); break;
            case 66:
                if (_dkFrame < 3) break;
                {
                    DkCheck(Gui.PopupOpen && DockManager.TryGetTabMenuItemRect("dockmenu/float", out _) && DockManager.TryGetTabMenuItemRect("dockmenu/max", out _) && DockManager.TryGetTabMenuItemRect("dockmenu/close", out _),
                        "right-clicking the maximized Shader Graph tab offers Float / Restore / Close");
                    if (!DockManager.TryGetTabMenuItemRect("dockmenu/float", out var fi)) { Next(99); break; }
                    Input.SetMouse(fi.center);
                    Next(67);
                }
                break;
            case 67:
                if (_dkFrame < 1) break;
                Input.MouseDown(0); Next(68); break;
            case 68: Input.MouseUp(0); Next(69); break;
            case 69:
                if (_dkFrame < 5) break;
                {
                    DkCheck(Dock.Floats.Count == 1 && Dock.Floats[0].Stack.Tabs.Contains("shadergraph"), "the Float menu item detaches the Shader Graph panel into a floating window");
                    DkCheck(Dock.Maximized == null, "floating the maximized Shader Graph panel restores the normal layout");
                    DkCheck(Dock.TryGetPanelContentRect("shadergraph", out _), "the floating Shader Graph panel keeps its content rect");
                    Input.SetMouse(new Vector2(8, 8));
                    Next(70);
                }
                break;
            case 70:
                if (_dkFrame < 4) break;
                {
                    // drag the floating Shader Graph window by its title bar over the Scene panel -> docks back as a tab
                    if (Dock.Floats.Count != 1 || !Dock.GetLeafRectOfTab("scene", out var sl)) { DkCheck(false, "floating shadergraph window & scene leaf found"); Next(99); break; }
                    var fr = Dock.Floats[0].Rect;
                    // grab an empty part of the float title bar (right of the tab pill)
                    var grab = new Vector2(fr.x + fr.width * 0.72f, fr.y + 12);
                    StartDrag(grab, new Vector2(sl.center.x, sl.center.y), () =>
                    {
                        DkCheck(Dock.Floats.Count == 0 && Dock.SameStack("shadergraph", "scene"), "dragging the floating Shader Graph window onto a panel docks it back as a tab");
                        CloseShaderGraph();
                        Dock.ResetDefault();
                        Input.SetMouse(new Vector2(8, 8));
                    });
                    Next(71);
                }
                break;
            case 71:
                if (_dkFrame < 4) break;
                Next(72);
                break;

            // ---- 17. closed panels reopen "in the last place": solo leaf, shared stack tab, floating window (+ persistence)
            case 72:
                if (_dkFrame < 4) break;
                {
                    Dock.ResetDefault(); Dock.ComputeLayout(dock);
                    if (!Dock.GetLeafRectOfTab("animation", out var ar0) || !Dock.GetLeafRectOfTab("project", out _)) { DkCheck(false, "default leaf rects found"); Next(99); break; }
                    bool wasSolo = !Dock.SameStack("animation", "project");
                    Dock.ClosePanel("animation");
                    DkCheck(!Dock.ContainsPanel("animation"), "closing the Animation panel removes it from the dock tree");
                    Dock.OpenPanel("animation");
                    Dock.ComputeLayout(dock);
                    Rect ar1 = default, pr1 = default;
                    bool back = Dock.GetLeafRectOfTab("animation", out ar1) & Dock.GetLeafRectOfTab("project", out pr1);
                    DkCheck(wasSolo && back && !Dock.SameStack("animation", "project") && ar1.x >= pr1.xMax - 1
                        && MathF.Abs(ar1.width - ar0.width) < 30f && MathF.Abs(ar1.height - ar0.height) < 2f,
                        $"reopening Animation restores its own leaf to the right of Project/Console (ar={ar1.width:F0}x{ar1.height:F0})");
                    Next(73);
                }
                break;
            case 73:
                if (_dkFrame < 4) break;
                {
                    Dock.ResetDefault(); Dock.ComputeLayout(dock);
                    if (!Dock.GetTabRect("animation", out var at) || !Dock.GetLeafRectOfTab("inspector", out var ir)) { DkCheck(false, "animation tab & inspector leaf found"); Next(99); break; }
                    StartDrag(new Vector2(at.center.x, at.center.y), new Vector2(ir.center.x, ir.center.y + 10), () => { });
                    Next(74);
                }
                break;
            case 74:
                if (_dkFrame < 4) break;
                {
                    bool moved = Dock.SameStack("animation", "inspector");
                    Dock.ClosePanel("animation");
                    DkCheck(moved && !Dock.ContainsPanel("animation") && Dock.ContainsPanel("inspector"), "Animation dragged into the Inspector stack then closed");
                    Dock.OpenPanel("animation");
                    Dock.ComputeLayout(dock);
                    DkCheck(Dock.SameStack("animation", "inspector") && Dock.IsVisibleActive("animation") && Dock.Maximized == null,
                        "reopening Animation docks it back into the Inspector stack as a tab (its last place)");
                    Next(75);
                }
                break;
            case 75:
                if (_dkFrame < 4) break;
                {
                    Dock.ResetDefault(); Dock.ComputeLayout(dock);
                    Dock.FloatPanel("console", new Vector2(760, 420));
                    Dock.ComputeLayout(dock);
                    if (Dock.Floats.Count != 1) { DkCheck(false, "floating console created for last-place test"); Next(99); break; }
                    var r0 = Dock.Floats[0].Rect;
                    Dock.ClosePanel("console");
                    DkCheck(Dock.Floats.Count == 0 && !Dock.ContainsPanel("console"), "closing a floating panel removes its window");
                    Dock.OpenPanel("console");
                    bool rf = Dock.Floats.Count == 1 && Dock.Floats[0].Stack.Tabs.Contains("console");
                    var r1 = rf ? Dock.Floats[0].Rect : default;
                    DkCheck(rf && MathF.Abs(r1.x - r0.x) < 2f && MathF.Abs(r1.y - r0.y) < 2f && MathF.Abs(r1.width - r0.width) < 2f && MathF.Abs(r1.height - r0.height) < 2f,
                        $"reopening a closed floating panel restores its floating rect ({r1.x:F0},{r1.y:F0} {r1.width:F0}x{r1.height:F0})");
                    Dock.ClosePanel("console");
                    var saved = Dock.Save();
                    Dock.ResetDefault();
                    bool loaded = Dock.Load(saved);
                    Dock.ComputeLayout(dock);
                    Dock.OpenPanel("console");
                    bool rf2 = Dock.Floats.Count == 1 && Dock.Floats[0].Stack.Tabs.Contains("console");
                    var r2 = rf2 ? Dock.Floats[0].Rect : default;
                    DkCheck(loaded && rf2 && MathF.Abs(r2.x - r0.x) < 2f && MathF.Abs(r2.y - r0.y) < 2f && MathF.Abs(r2.width - r0.width) < 2f,
                        "the remembered float location survives layout save/load");
                    Dock.ResetDefault();
                    Input.SetMouse(new Vector2(8, 8));
                    Next(99);
                }
                break;

            case 99:
                if (_dkFrame < 2) break;
                Debug.Log(_dkFails == 0 ? "DOCKTEST RESULT: PASS" : $"DOCKTEST RESULT: FAIL ({_dkFails})");
                _window.Close();
                break;
        }
    }

    struct CamState { public Vector3 pos, target; public float yaw, dist; }
    CamState _dkFrames0; Vector2 _dkFromVp, _dkPressMouse;
    GameObject _dkSel0;
    float _dkYaw0;

    Vector2 _dkVpPoint(float fx, float fy) => new(SceneViewport.x + SceneViewport.width * fx, SceneViewport.y + SceneViewport.height * fy);
    CamState _camFrameState() => new() { pos = _camPos, target = _camTarget, yaw = _camYaw, dist = _camDist };

    // ================================================================== visual demo: hold a tab drag over a panel to capture the drop indicator
    int _dmFrame; Vector2 _dmTab;
    public void InitDockDragDemo() { _dmFrame = 0; _gizmoScript = DemoDockDragScript; }

    void DemoDockDragScript(int frame)
    {
        _dmFrame++;
        if (_dmFrame < 30) return;
        if (_dmFrame == 30) { Dock.ResetDefault(); Dock.ComputeLayout(_rectDock); return; }
        if (_dmFrame == 34)
        {
            if (Dock.GetTabRect("animation", out var at)) { _dmTab = new Vector2(at.center.x, at.center.y); Input.SetMouse(_dmTab); }
            return;
        }
        if (_dmFrame == 36) { Input.MouseDown(0); return; }
        if (_dmFrame >= 37 && _dmFrame <= 52)
        {
            float t = Mathf.Clamp01((_dmFrame - 37) / 12f);
            if (Dock.GetLeafRectOfTab("scene", out var sl))
            {
                var target = new Vector2(sl.x + sl.width * 0.82f, sl.y + sl.height * 0.5f);
                Input.SetMouse(Vector2.Lerp(_dmTab, target, t));
            }
        }
        // keep holding the button so the drop indicator stays visible for the capture
    }
}
