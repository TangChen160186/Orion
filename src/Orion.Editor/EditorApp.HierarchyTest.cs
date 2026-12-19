using Orion.Assets;
using Orion.UI;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    // End-to-end regression for the Unity-style hierarchy panel (--hierarchy-test), driven by synthetic mouse / keyboard input
    // through the real UI frame loop: expand / collapse, multi-selection, rename, active toggle, context menus,
    // drag & drop reparent / reorder (with undo), search filter, live search typing and keyboard navigation.
    int _htPhase = -1, _htFrame, _htFails, _htSub;

    // synthetic gesture engine (one frame = one step)
    bool _htBusy; int _htStep, _htFrames, _htKind; // kind: 0 click, 1 right click, 2 drag, 3 double click
    Vector2 _htFrom, _htTo;
    Action _htAfter;

    public void InitHierarchyTest()
    {
        _htPhase = 0; _htFrame = 0; _htFails = 0; _htSub = 0;
        _gizmoScript = HierarchyTestScript;
        // the regression test must not depend on the user's persisted layout or camera pose
        Dock.ResetDefault();
        ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f);
        SceneCollapsed = false; Collapsed.Clear(); HierarchySearch = "";
        TestHoldAlt = false; TestHoldCtrl = false; TestHoldShift = false;
        // the hierarchy regression counts the 30 objects of the original sample scene: remove the imported robot (in-memory only)
        var robotForTest = Scene.Find("Robot");
        if (robotForTest != null) Scene.Destroy(robotForTest);
        var gold = Scene.Find("Ball Gold");
        if (gold != null) Select(gold);
    }

    void HtCheck(bool cond, string name)
    {
        if (!cond) { _htFails++; Debug.LogError("HIERTEST FAIL: " + name); }
        else Debug.Log("HIERTEST ok: " + name);
    }

    bool HtRowVisible(string name) => Scene.Find(name) is GameObject g && Panels.TryGetRowRect(g, out _);

    void HtGesture(int kind, Vector2 from, Vector2 to, Action after)
    {
        _htBusy = true; _htKind = kind; _htStep = 0; _htFrames = 0;
        _htFrom = from; _htTo = to; _htAfter = after;
        Input.ResetClickHistory();
        Input.SetMouse(from);
    }
    void HtClick(Vector2 at, Action after) => HtGesture(0, at, at, after);
    void HtRightClick(Vector2 at, Action after) => HtGesture(1, at, at, after);
    void HtDrag(Vector2 from, Vector2 to, Action after) => HtGesture(2, from, to, after);
    void HtDoubleClick(Vector2 at, Action after) => HtGesture(3, at, at, after);

    Vector2 HtDir() { var d = _htTo - _htFrom; return d.sqrMagnitude < 1e-4f ? new Vector2(1, 0) : d.normalized; }
    Vector2 HtStartPt() { var d = _htTo - _htFrom; return d.sqrMagnitude > 100f ? _htFrom + d.normalized * 10f : _htFrom; }

    bool HtTickGesture()
    {
        if (!_htBusy) return false;
        switch (_htStep)
        {
            case 0: _htStep = 1; break; // hover frame (layout settles, mouse rests at the start point)
            case 1: Input.MouseDown(_htKind == 1 ? 1 : 0); _htStep = 2; _htFrames = 0; break; // press
            case 2:
                if (_htKind == 0) { Input.MouseUp(0); _htStep = 5; }                       // click -> release
                else if (_htKind == 1) { Input.SetMouse(_htTo); Input.MouseUp(1); _htStep = 5; } // right click
                else if (_htKind == 3) { Input.MouseUp(0); _htStep = 8; _htFrames = 0; }    // double click: gap, then press again
                else { Input.SetMouse(_htFrom + HtDir() * 10f); _htStep = 3; _htFrames = 0; } // drag past the threshold
                break;
            case 3:
                _htFrames++;
                Input.SetMouse(Vector2.Lerp(HtStartPt(), _htTo, Mathf.Clamp01(_htFrames / 6f)));
                if (_htFrames >= 6) _htStep = 4;
                break;
            case 4: Input.SetMouse(_htTo); Input.MouseUp(0); _htStep = 5; break; // release at the target
            case 5: _htStep = 6; break;
            case 6: _htStep = 7; break;
            case 7:
                _htBusy = false;
                var cb = _htAfter; _htAfter = null;
                cb?.Invoke();
                break;
            case 8:
                _htFrames++;
                if (_htFrames >= 2) { _htStep = 1; _htKind = 0; } // second press at the same spot -> Input.DoubleClick
                break;
        }
        return true;
    }

    void HierarchyTestScript(int frame)
    {
        if (HtTickGesture()) return;
        _htFrame++;
        void Next(int p) { _htPhase = p; _htFrame = 0; }

        switch (_htPhase)
        {
            // ============================================================ 0. setup
            case 0:
                if (_htFrame < 30) break;
                Dock.ResetDefault(); SceneCollapsed = false; Collapsed.Clear(); HierarchySearch = "";
                var g0 = Scene.Find("Ball Gold"); if (g0 != null) Select(g0);
                Input.SetMouse(new Vector2(8, 8));
                Next(1);
                break;

            // ============================================================ 1. baseline rows
            case 1:
                if (_htFrame < 5) break;
                {
                    int total = Scene.AllGameObjects().Count();
                    HtCheck(total == 30, $"sample scene has 30 objects (got {total})");
                    HtCheck(VisibleHierarchy.Count == total, $"all objects listed when fully expanded (rows={VisibleHierarchy.Count})");
                    HtCheck(HtRowVisible("Environment") && HtRowVisible("Ground") && HtRowVisible("Main Camera"), "rows exist for roots, children and deep entries");
                    bool foEnv = Scene.Find("Environment") is GameObject env && Panels.TryGetRowFoldoutRect(env, out _);
                    bool foLeaf = Scene.Find("Ground") is GameObject gr && Panels.TryGetRowFoldoutRect(gr, out _);
                    HtCheck(foEnv && !foLeaf, "foldout exists for parents only");
                    HtCheck(SelectedObject != null && SelectedObject.Name == "Ball Gold", "initial selection is Ball Gold");
                    Next(2);
                }
                break;

            // ============================================================ 2. collapse / expand by clicking the foldout
            case 2:
                if (_htFrame < 2) break;
                {
                    var env = Scene.Find("Environment");
                    if (env == null || !Panels.TryGetRowFoldoutRect(env, out var fo)) { HtCheck(false, "environment foldout found"); Next(99); break; }
                    HtClick(fo.center, () =>
                    {
                        HtCheck(IsCollapsed(Scene.Find("Environment")), "clicking the foldout collapses Environment");
                        HtCheck(!HtRowVisible("Ground"), "children are hidden after collapsing the parent");
                        HtCheck(VisibleHierarchy.Count == 30 - 7, $"visible rows drop by 7 children (rows={VisibleHierarchy.Count})");
                    });
                    Next(3);
                }
                break;
            case 3:
                if (_htFrame < 2) break;
                {
                    var env = Scene.Find("Environment");
                    if (env == null || !Panels.TryGetRowFoldoutRect(env, out var fo)) { HtCheck(false, "environment foldout found again"); Next(99); break; }
                    HtClick(fo.center, () =>
                    {
                        HtCheck(!IsCollapsed(Scene.Find("Environment")), "clicking the foldout again expands Environment");
                        HtCheck(HtRowVisible("Ground"), "children are visible again");
                    });
                    Next(4);
                }
                break;

            // ============================================================ 3. clicking the row label selects (does not toggle the foldout)
            case 4:
                if (_htFrame < 2) break;
                {
                    var env = Scene.Find("Environment");
                    if (env == null || !Panels.TryGetRowRect(env, out var row)) { HtCheck(false, "environment row found"); Next(99); break; }
                    HtClick(new Vector2(row.x + 100, row.center.y), () =>
                    {
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Environment", "clicking a row label selects the object");
                        HtCheck(!IsCollapsed(Scene.Find("Environment")), "clicking the label does not collapse the object");
                    });
                    Next(5);
                }
                break;

            // ============================================================ 4. nested test chain for Alt+click recursive expand / collapse
            case 5:
                if (_htFrame < 2) break;
                {
                    SetUndoLabel("Create Test Chain");
                    var a = Scene.CreateGameObject("T_A");
                    var b = Scene.CreateGameObject("T_B", a.Transform);
                    var c = Scene.CreateGameObject("T_C", b.Transform);
                    Scene.CreateGameObject("T_D", c.Transform);
                    Scene.MarkChanged();
                    Next(6);
                }
                break;
            case 6:
                if (_htFrame < 3) break;
                {
                    var a = Scene.Find("T_A");
                    if (a == null || !Panels.TryGetRowFoldoutRect(a, out var fo)) { HtCheck(false, "T_A foldout found"); Next(99); break; }
                    HtCheck(HtRowVisible("T_D") && VisibleHierarchy.Count == 34, $"nested test chain is listed (rows={VisibleHierarchy.Count})");
                    TestHoldAlt = true;
                    HtClick(fo.center, () =>
                    {
                        TestHoldAlt = false;
                        HtCheck(IsCollapsed(Scene.Find("T_A")) && IsCollapsed(Scene.Find("T_B")) && IsCollapsed(Scene.Find("T_C")), "Alt+click collapses the whole subtree");
                        HtCheck(!HtRowVisible("T_B") && !HtRowVisible("T_D"), "descendants hidden after recursive collapse");
                    });
                    Next(7);
                }
                break;
            case 7:
                if (_htFrame < 3) break;
                {
                    var a = Scene.Find("T_A");
                    if (a == null || !Panels.TryGetRowFoldoutRect(a, out var fo)) { HtCheck(false, "T_A foldout found again"); Next(99); break; }
                    TestHoldAlt = true;
                    HtClick(fo.center, () =>
                    {
                        TestHoldAlt = false;
                        HtCheck(!IsCollapsed(Scene.Find("T_A")) && !IsCollapsed(Scene.Find("T_B")) && !IsCollapsed(Scene.Find("T_C")), "Alt+click expands the whole subtree");
                        HtCheck(HtRowVisible("T_B") && HtRowVisible("T_C") && HtRowVisible("T_D"), "descendants visible after recursive expand");
                    });
                    Next(8);
                }
                break;

            // ============================================================ 5. multi-selection: click, Ctrl+click, Shift+click
            case 8:
                if (_htFrame < 2) break;
                {
                    var gold = Scene.Find("Ball Gold");
                    if (gold == null || !Panels.TryGetRowRect(gold, out var row)) { HtCheck(false, "Ball Gold row found"); Next(99); break; }
                    HtClick(new Vector2(row.x + 100, row.center.y), () =>
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Ball Gold" && Selection.Count == 1, "click selects a single object"));
                    Next(9);
                }
                break;
            case 9:
                if (_htFrame < 2) break;
                {
                    var chrome = Scene.Find("Ball Chrome");
                    if (chrome == null || !Panels.TryGetRowRect(chrome, out var row)) { HtCheck(false, "Ball Chrome row found"); Next(99); break; }
                    TestHoldCtrl = true;
                    HtClick(new Vector2(row.x + 100, row.center.y), () =>
                    {
                        TestHoldCtrl = false;
                        var g = Scene.Find("Ball Gold"); var c = Scene.Find("Ball Chrome");
                        HtCheck(Selection.Count == 2 && Selection.Contains(g) && Selection.Contains(c), $"Ctrl+click adds to the selection (count={Selection.Count})");
                        HtCheck(SelectedObject == c, "Ctrl+click makes the clicked object primary");
                    });
                    Next(10);
                }
                break;
            case 10:
                if (_htFrame < 2) break;
                {
                    var blue = Scene.Find("Ball Matte Blue");
                    if (blue == null || !Panels.TryGetRowRect(blue, out var row)) { HtCheck(false, "Ball Matte Blue row found"); Next(99); break; }
                    TestHoldShift = true;
                    HtClick(new Vector2(row.x + 100, row.center.y), () =>
                    {
                        TestHoldShift = false;
                        var g = Scene.Find("Ball Gold"); var c = Scene.Find("Ball Chrome"); var cu = Scene.Find("Ball Copper"); var b = Scene.Find("Ball Matte Blue");
                        HtCheck(Selection.Count == 3 && Selection.Contains(c) && Selection.Contains(cu) && Selection.Contains(b) && !Selection.Contains(g), $"Shift+click selects the visible range from the anchor (count={Selection.Count})");
                        HtCheck(SelectedObject == b, "Shift+click makes the range end primary");
                    });
                    Next(11);
                }
                break;
            case 11:
                switch (_htFrame)
                {
                    case 1: Input.SetMouse(new Vector2(Panels.HierarchyContentRect.x + 60, Panels.HierarchyContentRect.y + 420)); break;
                    case 2: TestHoldCtrl = true; break; // takes effect next frame in UpdateModifiers
                    case 3: Input.KeyDown(UIKey.A); break;
                    case 4:
                        {
                            TestHoldCtrl = false; Input.KeyUp(UIKey.A);
                            int total = Scene.AllGameObjects().Count();
                            HtCheck(Selection.Count == total, $"Ctrl+A selects all visible objects ({Selection.Count}/{total})");
                            Next(12);
                            break;
                        }
                }
                break;

            // ============================================================ 6. rename (F2 -> type -> Enter, undo)
            case 12:
                switch (_htFrame)
                {
                    case 1: Select(Scene.Find("Ball Gold")); Input.SetMouse(new Vector2(700, 500)); break;
                    case 2: Input.KeyDown(UIKey.F2); break;
                    case 3:
                        Input.KeyUp(UIKey.F2);
                        HtCheck(RenamingObject != null && Gui.IsEditing && Gui.EditingId == "hier-rename", "F2 starts inline rename editing");
                        Input.Char('X'); Input.Char('Y');
                        break;
                    case 4: Input.KeyDown(UIKey.Enter); break;
                    case 5:
                        Input.KeyUp(UIKey.Enter);
                        HtCheck(Scene.Find("Ball GoldXY") != null && RenamingObject == null, "Enter commits the new name (Ball GoldXY)");
                        break;
                    case 6: HtCheck(SelectedObject != null && SelectedObject.Name == "Ball GoldXY", "renamed object stays selected"); break;
                    case 7: UndoAction(); break;
                    case 9:
                        HtCheck(Scene.Find("Ball Gold") != null && Scene.Find("Ball GoldXY") == null, "undo restores the old name");
                        Select(Scene.Find("Ball Gold"));
                        Next(13);
                        break;
                }
                break;

            // ============================================================ 7. active toggle checkbox
            case 13:
                if (_htFrame < 3) break;
                {
                    var lamp = Scene.Find("Amber Lamp");
                    if (lamp == null || !Panels.TryGetRowRect(lamp, out var row)) { HtCheck(false, "Amber Lamp row found"); Next(99); break; }
                    HtClick(Panels.ActiveToggleRect(row).center, () =>
                    {
                        var l = Scene.Find("Amber Lamp");
                        HtCheck(l != null && !l.ActiveSelf, "checkbox click deactivates the object");
                        HtCheck(l != null && !l.ActiveInHierarchy, "deactivated object is inactive in hierarchy");
                    });
                    Next(14);
                }
                break;
            case 14:
                if (_htFrame < 3) break;
                {
                    var lamp = Scene.Find("Amber Lamp");
                    if (lamp == null || !Panels.TryGetRowRect(lamp, out var row)) { HtCheck(false, "inactive Amber Lamp row still drawn"); Next(99); break; }
                    HtClick(Panels.ActiveToggleRect(row).center, () =>
                    {
                        var l = Scene.Find("Amber Lamp");
                        HtCheck(l != null && l.ActiveSelf && l.ActiveInHierarchy, "clicking the unchecked box activates the object again");
                    });
                    Next(15);
                }
                break;

            // ============================================================ 8. context menu: right click -> Duplicate
            case 15:
                if (_htFrame < 3) break;
                {
                    Input.SetMouse(new Vector2(700, 500));
                    var hc = Scene.Find("Hover Cube");
                    if (hc == null || !Panels.TryGetRowRect(hc, out var row)) { HtCheck(false, "Hover Cube row found"); Next(99); break; }
                    HtRightClick(new Vector2(row.x + 100, row.center.y), () =>
                    {
                        HtCheck(Gui.PopupOpen, "right click opens the object context menu");
                        if (!Panels.TryGetContextItemRect("Duplicate", out var item)) { HtCheck(false, "context menu has a Duplicate item"); Next(99); return; }
                        HtClick(item.center, () =>
                        {
                            var clone = Scene.Find("Hover Cube (1)");
                            HtCheck(clone != null && clone.Transform.Parent == null, "context menu Duplicate creates 'Hover Cube (1)' as a sibling");
                            HtCheck(clone != null && SelectedObject == clone, "duplicated object becomes the selection");
                            HtCheck(!Gui.PopupOpen, "context menu closes after choosing an item");
                        });
                    });
                    Next(16);
                }
                break;
            case 16:
                if (_htFrame < 4) break;
                UndoAction();
                Next(17);
                break;
            case 17:
                if (_htFrame < 4) break;
                HtCheck(Scene.Find("Hover Cube (1)") == null && Scene.Find("Hover Cube") != null, "undo removes the duplicate");
                Next(18);
                break;

            // ============================================================ 9. drag & drop: drop on a row center -> become child (world position kept)
            case 18:
                if (_htFrame < 3) break;
                {
                    var hc = Scene.Find("Hover Cube"); var ms = Scene.Find("Material Showcase");
                    if (hc == null || ms == null || !Panels.TryGetRowRect(hc, out var hcRow) || !Panels.TryGetRowRect(ms, out var msRow)) { HtCheck(false, "rows found for reparent drag"); Next(99); break; }
                    _htSubPos = hc.Transform.Position;
                    HtDrag(new Vector2(hcRow.x + 100, hcRow.center.y), new Vector2(msRow.x + 100, msRow.center.y), () =>
                    {
                        var moved = Scene.Find("Hover Cube");
                        HtCheck(moved != null && moved.Transform.Parent != null && moved.Transform.Parent.GameObject.Name == "Material Showcase", "dropping on a row center parents the object under it");
                        HtCheck(moved != null && moved.Transform.GetSiblingIndex() == 7, $"dropped child is appended as the last child (idx={moved?.Transform.GetSiblingIndex()})");
                        HtCheck(moved != null && (moved.Transform.Position - _htSubPos).magnitude < 0.01f, $"world position preserved on reparent (delta={(moved != null ? (moved.Transform.Position - _htSubPos).magnitude : -1):F4})");
                    });
                    Next(19);
                }
                break;
            case 19:
                if (_htFrame == 3) UndoAction();
                if (_htFrame < 6) break;
                {
                    var hc = Scene.Find("Hover Cube");
                    HtCheck(hc != null && hc.Transform.Parent == null && Scene.Roots.IndexOf(hc) == 3, $"undo restores the previous parent and sibling order (idx={Scene.Roots.IndexOf(hc)})");
                    HtCheck(hc != null && (hc.Transform.Position - _htSubPos).magnitude < 0.01f, "undo keeps the world position");
                    Next(20);
                }
                break;

            // ============================================================ 10. drag & drop: drop below the last row -> move to scene root (end)
            case 20:
                if (_htFrame < 3) break;
                {
                    var hc = Scene.Find("Hover Cube");
                    if (hc == null || !Panels.TryGetRowRect(hc, out var hcRow) || VisibleHierarchy.Count == 0) { HtCheck(false, "rows found for root drop"); Next(99); break; }
                    var last = VisibleHierarchy[^1];
                    if (!Panels.TryGetRowRect(last, out var lastRow)) { HtCheck(false, "last row rect found"); Next(99); break; }
                    var content = Panels.HierarchyContentRect;
                    var target = new Vector2(content.x + 90, MathF.Min(content.yMax - 6, lastRow.yMax + 12));
                    HtDrag(new Vector2(hcRow.x + 100, hcRow.center.y), target, () =>
                    {
                        var moved = Scene.Find("Hover Cube");
                        HtCheck(moved != null && moved.Transform.Parent == null && Scene.Roots[^1] == moved, "dropping in the empty area below the tree moves the object to the end of the scene root");
                        HtCheck(moved != null && (moved.Transform.Position - _htSubPos).magnitude < 0.01f, "world position preserved when moving to root");
                    });
                    Next(21);
                }
                break;
            case 21:
                if (_htFrame == 3) UndoAction();
                if (_htFrame < 6) break;
                HtCheck(Scene.Find("Hover Cube") is GameObject h1 && h1.Transform.Parent == null && Scene.Roots.IndexOf(h1) == 3, "undo restores Hover Cube as root #3");
                Next(22);
                break;

            // ============================================================ 11. sibling reorder: drop on the bottom quarter of a row
            case 22:
                if (_htFrame < 3) break;
                {
                    var gold = Scene.Find("Ball Gold"); var chrome = Scene.Find("Ball Chrome");
                    if (gold == null || chrome == null || !Panels.TryGetRowRect(gold, out var gRow) || !Panels.TryGetRowRect(chrome, out var cRow)) { HtCheck(false, "ball rows found for sibling reorder"); Next(99); break; }
                    HtDrag(new Vector2(gRow.x + 100, gRow.center.y), new Vector2(cRow.x + 100, cRow.y + 17f), () =>
                    {
                        var g = Scene.Find("Ball Gold"); var c = Scene.Find("Ball Chrome");
                        HtCheck(g != null && c != null && g.Transform.GetSiblingIndex() == c.Transform.GetSiblingIndex() + 1, $"drop on the lower edge reorders after the target (gold={g?.Transform.GetSiblingIndex()} chrome={c?.Transform.GetSiblingIndex()})");
                        HtCheck(g != null && g.Transform.GetSiblingIndex() == 2, "Ball Gold lands in the slot right after Ball Chrome");
                    });
                    Next(23);
                }
                break;
            case 23:
                if (_htFrame == 3) UndoAction();
                if (_htFrame < 6) break;
                HtCheck(Scene.Find("Ball Gold") is GameObject g2 && g2.Transform.GetSiblingIndex() == 1 && Scene.Find("Ball Chrome") is GameObject c2 && c2.Transform.GetSiblingIndex() == 2, "undo restores the sibling order");
                Next(24);
                break;

            // ============================================================ 12. invalid drop: parent onto its own descendant is rejected
            case 24:
                if (_htFrame < 3) break;
                {
                    var ms = Scene.Find("Material Showcase"); var chrome = Scene.Find("Ball Chrome");
                    if (ms == null || chrome == null || !Panels.TryGetRowRect(ms, out var mRow) || !Panels.TryGetRowRect(chrome, out var cRow)) { HtCheck(false, "rows found for invalid drop"); Next(99); break; }
                    HtDrag(new Vector2(mRow.x + 100, mRow.center.y), new Vector2(cRow.x + 100, cRow.center.y), () =>
                    {
                        var m = Scene.Find("Material Showcase");
                        HtCheck(m != null && m.Transform.Parent == null && Scene.Find("Ball Chrome") is GameObject c && c.Transform.Parent == m.Transform, "dropping a parent onto its own descendant is rejected");
                    });
                    Next(25);
                }
                break;

            // ============================================================ 13. search filter: name / t:type / -negation
            case 25:
                switch (_htFrame)
                {
                    case 1: Input.SetMouse(new Vector2(8, 8)); HierarchySearch = "gold"; break;
                    case 3:
                        HtCheck(VisibleHierarchy.Count == 2 && VisibleHierarchy.Contains(Scene.Find("Ball Gold")) && VisibleHierarchy.Contains(Scene.Find("Material Showcase")), $"name search shows the match plus its ancestors (rows={VisibleHierarchy.Count})");
                        HierarchySearch = "t:Light";
                        break;
                    case 5:
                        HtCheck(VisibleHierarchy.Count == 6 && VisibleHierarchy.Contains(Scene.Find("Sun")) && VisibleHierarchy.Contains(Scene.Find("Lighting")) && !VisibleHierarchy.Contains(Scene.Find("Ball Gold")), $"t:Light shows lights plus the group ancestor (rows={VisibleHierarchy.Count})");
                        HierarchySearch = "t:light -sun";
                        break;
                    case 7:
                        HtCheck(VisibleHierarchy.Count == 5 && !VisibleHierarchy.Contains(Scene.Find("Sun")) && VisibleHierarchy.Contains(Scene.Find("Hero Spot")), $"negated term excludes Sun (rows={VisibleHierarchy.Count})");
                        HierarchySearch = "";
                        break;
                    case 9:
                        HtCheck(VisibleHierarchy.Count == Scene.AllGameObjects().Count(), "clearing the search restores the full tree");
                        Next(26);
                        break;
                }
                break;

            // ============================================================ 14. live search box: click field, type, Enter commits, clear button
            case 26:
                if (_htFrame < 2) break;
                {
                    if (!Panels.TryGetSearchFieldRects(out var sf, out _)) { HtCheck(false, "search field rect available"); Next(99); break; }
                    HtClick(new Vector2(sf.x + 40, sf.center.y), () => HtCheck(Panels.IsHierarchySearchEditing, "clicking the search box starts inline editing"));
                    Next(27);
                }
                break;
            case 27:
                switch (_htFrame)
                {
                    case 1: Input.Char('b'); break;
                    case 2: Input.Char('a'); Input.Char('l'); Input.Char('l'); break;
                    case 3:
                        HtCheck(VisibleHierarchy.Count == 9 && VisibleHierarchy.Contains(Scene.Find("Physics Ball")) && VisibleHierarchy.Contains(Scene.Find("Material Showcase")) && !VisibleHierarchy.Contains(Scene.Find("Hero Torus")), $"live filtering while typing 'ball' shows the 8 matches + the parent (rows={VisibleHierarchy.Count})");
                        Input.KeyDown(UIKey.Enter);
                        break;
                    case 4:
                        Input.KeyUp(UIKey.Enter);
                        HtCheck(HierarchySearch == "ball" && !Gui.IsEditing, $"Enter commits the search text (search='{HierarchySearch}')");
                        break;
                    case 5:
                        {
                            if (!Panels.TryGetSearchFieldRects(out _, out var clr) || clr.width < 1) { HtCheck(false, "clear button visible with search text"); Next(99); break; }
                            HtClick(clr.center, () =>
                            {
                                HtCheck(HierarchySearch == "" && VisibleHierarchy.Count == Scene.AllGameObjects().Count(), "clear button resets the search and restores the tree");
                            });
                            break;
                        }
                    case 12: Next(28); break;
                }
                break;
            case 28:
                if (_htFrame < 3) break;
                HtCheck(VisibleHierarchy.Count == Scene.AllGameObjects().Count() && HierarchySearch == "", "search fully cleared after clicking the clear button");
                Next(29);
                break;

            // ============================================================ 15. keyboard navigation: Up / Down / Left / Right / Home / End
            case 29:
                if (_htFrame < 2) break;
                {
                    var gold = Scene.Find("Ball Gold");
                    if (gold == null || !Panels.TryGetRowRect(gold, out var gr)) { HtCheck(false, "Ball Gold row found for keyboard nav"); Next(99); break; }
                    HtClick(new Vector2(gr.x + 110, gr.center.y), () => HtCheck(SelectedObject != null && SelectedObject.Name == "Ball Gold", "click selects Ball Gold before keyboard navigation"));
                    Next(30);
                }
                break;
            case 30:
                switch (_htFrame)
                {
                    case 1: Input.KeyDown(UIKey.Down); break;
                    case 2:
                        Input.KeyUp(UIKey.Down);
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Ball Chrome", $"Down arrow moves the selection to the next visible row (got {SelectedObject?.Name})");
                        Input.KeyDown(UIKey.Right);
                        break;
                    case 3:
                        Input.KeyUp(UIKey.Right);
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Ball Chrome", "Right arrow on a leaf object keeps the selection");
                        Input.KeyDown(UIKey.Up);
                        break;
                    case 4:
                        Input.KeyUp(UIKey.Up);
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Ball Gold", $"Up arrow moves the selection to the previous row (got {SelectedObject?.Name})");
                        Input.KeyDown(UIKey.Up);
                        break;
                    case 5:
                        Input.KeyUp(UIKey.Up);
                        Input.KeyDown(UIKey.Up);
                        break;
                    case 6:
                        Input.KeyUp(UIKey.Up);
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Material Showcase", $"navigating up to a parent row (got {SelectedObject?.Name})");
                        Input.KeyDown(UIKey.Right);
                        break;
                    case 7:
                        Input.KeyUp(UIKey.Right);
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Ball Red Paint", $"Right arrow on an expanded parent selects its first child (got {SelectedObject?.Name})");
                        Input.KeyDown(UIKey.Left);
                        break;
                    case 8:
                        Input.KeyUp(UIKey.Left);
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Material Showcase", $"Left arrow on a child selects its parent (got {SelectedObject?.Name})");
                        Input.KeyDown(UIKey.Left);
                        break;
                    case 9:
                        Input.KeyUp(UIKey.Left);
                        HtCheck(IsCollapsed(Scene.Find("Material Showcase")), "Left arrow collapses an expanded parent");
                        Input.KeyDown(UIKey.Right);
                        break;
                    case 10:
                        Input.KeyUp(UIKey.Right);
                        HtCheck(!IsCollapsed(Scene.Find("Material Showcase")), "Right arrow expands a collapsed parent");
                        Input.KeyDown(UIKey.End);
                        break;
                    case 11:
                        Input.KeyUp(UIKey.End);
                        HtCheck(VisibleHierarchy.Count > 0 && SelectedObject == VisibleHierarchy[^1], $"End selects the last visible row (got {SelectedObject?.Name})");
                        Input.KeyDown(UIKey.Home);
                        break;
                    case 12:
                        Input.KeyUp(UIKey.Home);
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Environment", $"Home selects the first visible row (got {SelectedObject?.Name})");
                        Next(31);
                        break;
                }
                break;

            // ============================================================ 16. scene header foldout
            case 31:
                if (_htFrame < 3) break;
                {
                    if (!Panels.TryGetSceneHeaderRects(out _, out var sfo)) { HtCheck(false, "scene header rect available"); Next(99); break; }
                    HtClick(sfo.center, () =>
                    {
                        HtCheck(SceneCollapsed, "clicking the scene foldout collapses the scene tree");
                        HtCheck(VisibleHierarchy.Count == 0 && !HtRowVisible("Environment"), "no object rows while the scene is collapsed");
                    });
                    Next(32);
                }
                break;
            case 32:
                if (_htFrame < 3) break;
                {
                    if (!Panels.TryGetSceneHeaderRects(out _, out var sfo)) { HtCheck(false, "scene header rect available again"); Next(99); break; }
                    HtClick(sfo.center, () =>
                    {
                        HtCheck(!SceneCollapsed && VisibleHierarchy.Count == Scene.AllGameObjects().Count(), "clicking the scene foldout again expands the tree");
                    });
                    Next(33);
                }
                break;

            // ============================================================ 17. copy / paste as child (keeps components) + undo
            case 33:
                switch (_htFrame)
                {
                    case 1:
                        Select(Scene.Find("Ball Gold"));
                        CopySelected();
                        HtCheck(HasClipboard, "CopySelected fills the clipboard");
                        PasteClipboard(Scene.Find("Material Showcase"));
                        break;
                    case 2:
                        {
                            var p = Scene.Find("Ball Gold (1)");
                            HtCheck(p != null && p.Transform.Parent != null && p.Transform.Parent.GameObject.Name == "Material Showcase", "PasteClipboard creates 'Ball Gold (1)' under the target parent");
                            HtCheck(p != null && p.GetComponent<SphereCollider>() != null && p.GetComponent<MeshRenderer>() != null, "pasted copy keeps its components");
                            HtCheck(p != null && SelectedObject == p && LastPasted == p, "pasted object becomes the selection");
                            break;
                        }
                    case 4: UndoAction(); break;
                    case 7:
                        HtCheck(Scene.Find("Ball Gold (1)") == null && Scene.Find("Ball Gold") != null, "undo removes the pasted object");
                        Next(34);
                        break;
                }
                break;

            // ============================================================ 18. cut + paste at root + context menu Delete
            case 34:
                switch (_htFrame)
                {
                    case 1:
                        Select(Scene.Find("T_D"));
                        CutSelected();
                        HtCheck(Scene.Find("T_D") == null && HasClipboard, "CutSelected removes the object and fills the clipboard");
                        break;
                    case 2:
                        PasteClipboard(null);
                        {
                            var p = Scene.Find("T_D");
                            HtCheck(p != null && p.Transform.Parent == null && Scene.Roots[^1] == p, "PasteClipboard(null) appends the object at the end of the scene roots");
                        }
                        break;
                    case 5: Input.SetMouse(new Vector2(700, 500)); break;
                    case 6:
                        {
                            var td = Scene.Find("T_D");
                            if (td == null || !Panels.TryGetRowRect(td, out var rr)) { HtCheck(false, "T_D row visible for context menu"); Next(99); break; }
                            HtRightClick(new Vector2(rr.x + 100, rr.center.y), () =>
                            {
                                HtCheck(Gui.PopupOpen, "right click opens the context menu again");
                                if (!Panels.TryGetContextItemRect("Delete", out var item)) { HtCheck(false, "context menu has a Delete item"); Next(99); return; }
                                HtClick(item.center, () =>
                                {
                                    HtCheck(Scene.Find("T_D") == null, "context menu Delete removes the object");
                                    HtCheck(!Gui.PopupOpen, "context menu closes after Delete");
                                });
                            });
                            break;
                        }
                    case 30: Next(35); break;
                }
                break;

            // ============================================================ 19. paste goes into the selected object's children; undo
            case 35:
                switch (_htFrame)
                {
                    case 1:
                        Select(Scene.Find("Ball Gold"));
                        CopySelected();
                        Select(Scene.Find("Environment"));
                        PasteIntoSelection();
                        break;
                    case 2:
                        {
                            var env = Scene.Find("Environment");
                            var pasted = env != null && env.Transform.ChildCount == 8 ? env.Transform.GetChild(7).GameObject : null;
                            HtCheck(pasted != null && pasted.Name == "Ball Gold" && pasted.Transform.Parent == env.Transform, "PasteIntoSelection pastes the clipboard into the selected object's children");
                            HtCheck(pasted != null && pasted.GetComponent<SphereCollider>() != null && pasted.GetComponent<MeshRenderer>() != null, "pasted child is appended to the selected parent and keeps its components");
                            HtCheck(pasted != null && SelectedObject == pasted, "pasted copy becomes the selection");
                            break;
                        }
                    case 3: UndoAction(); break;
                    case 6:
                        {
                            var env = Scene.Find("Environment");
                            var gold = Scene.Find("Material Showcase")?.Transform.Find("Ball Gold");
                            HtCheck(env != null && env.Transform.ChildCount == 7 && gold != null && gold.GameObject.GetComponent<SphereCollider>() != null, "undo removes the pasted-into-selection copy");
                            Next(36);
                            break;
                        }
                }
                break;
            case 36:
                if (_htFrame < 2) break;
                {
                    // ---- overflow the hierarchy so the scrollbar appears (16 extra roots)
                    SetUndoLabel("Create Scroll Test");
                    for (int i = 0; i < 16; i++) Scene.CreateGameObject($"Scr_{i:00}");
                    Scene.MarkChanged();
                    Collapsed.Clear();
                    Input.SetMouse(new Vector2(Panels.HierarchyContentRect.x + 80, Panels.HierarchyContentRect.y + 300));
                    Next(37);
                }
                break;

            // ============================================================ 20. scrolling: mouse wheel, scrollbar thumb drag, track click
            case 37:
                if (_htFrame < 4) break;
                {
                    int total = Scene.AllGameObjects().Count();
                    HtCheck(total == 49 && VisibleHierarchy.Count == 49, $"scroll test rows created (objects={total}, rows={VisibleHierarchy.Count})");
                    HtCheck(Gui.TryGetScrollBar("hierarchy", out _, out _), "scrollbar appears when the tree overflows");
                    HtCheck(Gui.GetScroll("hierarchy").Y < 0.5f, "scroll starts at the top");
                    Input.Scroll(-6f);
                    Next(38);
                }
                break;
            case 38:
                if (_htFrame < 2) break;
                {
                    float y = Gui.GetScroll("hierarchy").Y;
                    HtCheck(y > 100f, $"mouse wheel scrolls the hierarchy down (y={y:F0})");
                    HtCheck(!HtRowVisible("Environment") && HtRowVisible("Scr_15") && VisibleHierarchy.Count == 49, "rows scrolled out of view are culled while rows scrolled in are drawn");
                    Input.Scroll(6f);
                    Next(39);
                }
                break;
            case 39:
                if (_htFrame < 2) break;
                {
                    float y = Gui.GetScroll("hierarchy").Y;
                    HtCheck(y < 1f, $"mouse wheel scrolls back to the top (y={y:F1})");
                    if (!Gui.TryGetScrollBar("hierarchy", out var thumb, out var track)) { HtCheck(false, "scrollbar thumb/track rects available"); Next(99); break; }
                    _htBarY0 = thumb.y; _htBarX = thumb.center.x;
                    HtDrag(thumb.center, thumb.center + new Vector2(0, 110), () =>
                    {
                        float ny = Gui.GetScroll("hierarchy").Y;
                        bool bar = Gui.TryGetScrollBar("hierarchy", out var t2, out _);
                        HtCheck(ny > 60f, $"dragging the scrollbar thumb scrolls the tree (y={ny:F0})");
                        HtCheck(bar && t2.y > _htBarY0 + 50f, $"scrollbar thumb follows the pointer (thumb y {_htBarY0:F0} -> {(bar ? t2.y : -1):F0})");
                    });
                    Next(40);
                }
                break;
            case 40:
                if (_htFrame < 4) break;
                {
                    if (!Gui.TryGetScrollBar("hierarchy", out _, out var track)) { HtCheck(false, "scrollbar track rect available"); Next(99); break; }
                    HtClick(new Vector2(track.center.x, track.yMax - 8), () =>
                    {
                        float y = Gui.GetScroll("hierarchy").Y, max = Gui.GetScroll("hierarchy").Max;
                        HtCheck(max > 100f && y > max * 0.75f, $"clicking the scrollbar track jumps near the bottom (y={y:F0}/{max:F0})");
                    });
                    Next(41);
                }
                break;
            case 41:
                if (_htFrame < 4) break;
                {
                    for (int i = 0; i < 16; i++) { var g = Scene.Find($"Scr_{i:00}"); if (g != null) Scene.Destroy(g); }
                    Gui.SetScrollY("hierarchy", 0f);
                    Deselect();
                    Next(42);
                }
                break;
            case 42:
                if (_htFrame < 4) break;
                HtCheck(VisibleHierarchy.Count == 33 && !Gui.TryGetScrollBar("hierarchy", out _, out _), $"tree fits again after cleanup (rows={VisibleHierarchy.Count})");
                Next(43);
                break;

            // ============================================================ 21. multi-selection gizmo: anchor at selection centre, one drag transforms all selected objects
            case 43:
                if (_htFrame < 2) break;
                {
                    var gold = Scene.Find("Ball Gold"); var chrome = Scene.Find("Ball Chrome");
                    if (gold == null || chrome == null) { HtCheck(false, "balls found for multi gizmo test"); Next(99); break; }
                    SelectMany(new List<GameObject> { gold, chrome }, chrome);
                    Tool = 0; PivotCenter = true; LocalSpace = false;
                    Input.SetMouse(new Vector2(8, 8));
                    _htSubPos = gold.Transform.Position; _htSubPos2 = chrome.Transform.Position;
                    Next(44);
                }
                break;
            case 44:
                if (_htFrame < 4) break;
                {
                    var gold = Scene.Find("Ball Gold"); var chrome = Scene.Find("Ball Chrome");
                    Vector3 expect = (gold.Transform.Position + chrome.Transform.Position) * 0.5f;
                    Vector3 anchor = GizmoController.GetAnchor(this);
                    HtCheck((anchor - expect).magnitude < 0.05f, $"gizmo anchor sits at the centre of the multi-selection bounds (delta={(anchor - expect).magnitude:F4})");
                    var vp = SceneViewport;
                    if (!GizmoController.GetAxisScreenPoint(this, vp, 0, 0.55f, out var a0) || !GizmoController.GetAxisScreenPoint(this, vp, 0, 0.95f, out var a1)) { HtCheck(false, "gizmo X axis screen points available"); Next(99); break; }
                    Vector2 dir = a1 - a0; dir = dir.sqrMagnitude > 1e-4f ? dir.normalized : new Vector2(1, 0);
                    HtDrag(a0, a0 + dir * 90f, () =>
                    {
                        var g2 = Scene.Find("Ball Gold"); var c2 = Scene.Find("Ball Chrome");
                        Vector3 dg = g2.Transform.Position - _htSubPos, dc = c2.Transform.Position - _htSubPos2;
                        HtCheck(dg.magnitude > 0.15f && (dg - dc).magnitude < 1e-3f, $"multi-selection gizmo move translates every selected object by the same delta (|dg|={dg.magnitude:F3}, diff={(dg - dc).magnitude:F5})");
                        HtCheck(dg.x > 0.1f && MathF.Abs(dg.y) < 0.02f && MathF.Abs(dg.z) < 0.02f, $"dragging the X handle moves the whole group along +X (dx={dg.x:F2})");
                        HtCheck(SelectedObject == c2 && Selection.Count == 2, "multi-selection is preserved after the gizmo drag");
                    });
                    Next(45);
                }
                break;
            case 45:
                if (_htFrame < 3) break;
                UndoAction();
                Next(46);
                break;
            case 46:
                if (_htFrame < 4) break;
                HtCheck(Scene.Find("Ball Gold") is GameObject g46 && (g46.Transform.Position - _htSubPos).magnitude < 1e-3f && Scene.Find("Ball Chrome") is GameObject c46 && (c46.Transform.Position - _htSubPos2).magnitude < 1e-3f, "undo restores both objects moved by the multi-selection gizmo");
                Next(47);
                break;
            case 47:
                if (_htFrame < 2) break;
                Next(48);
                break;

            // ============================================================ 22. Project panel vs. Inspector: single click highlights only, double click opens in the Inspector
            case 48:
                if (_htFrame < 2) break;
                {
                    Dock.OpenPanel("project"); Dock.Activate("project");
                    ProjectFolder = "Assets/Materials"; ProjectSearch = "Gold";
                    var hero = Scene.Find("Hero Torus");
                    if (hero != null) Select(hero);
                    Input.SetMouse(new Vector2(8, 8));
                    Next(49);
                }
                break;
            case 49:
                if (_htFrame < 4) break;
                {
                    var goldE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                    if (goldE == null || !Panels.TryGetProjectCellRect(goldE, out var cell)) { HtCheck(false, "project cell for Gold is drawn"); Next(99); break; }
                    HtCheck(SelectedObject != null && SelectedObject.Name == "Hero Torus" && SelectedAsset == null, "baseline: Inspector shows Hero Torus");
                    HtClick(cell.center, () =>
                    {
                        var g = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                        HtCheck(ProjectSelected != null && ReferenceEquals(ProjectSelected, g), "single click highlights the asset in the Project panel");
                        HtCheck(SelectedAsset == null && SelectedObject != null && SelectedObject.Name == "Hero Torus", "single click in the Project panel keeps the Inspector on the selected object");
                    });
                    Next(50);
                }
                break;
            case 50:
                if (_htFrame < 3) break;
                {
                    var goldE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                    if (goldE == null || !Panels.TryGetProjectCellRect(goldE, out var cell)) { HtCheck(false, "project cell for Gold still drawn"); Next(99); break; }
                    HtDoubleClick(cell.center, () =>
                    {
                        HtCheck(SelectedAsset != null && SelectedAsset.Name == "Gold", "double click opens the asset in the Inspector");
                        HtCheck(SelectedObject == null && Selection.Count == 0, "opening an asset clears the object selection");
                        HtCheck(ProjectSelected != null && ProjectSelected.Name == "Gold", "double-clicked asset stays highlighted in the Project panel");
                        HtCheck(ReferenceEquals(SelectedAsset, ProjectSelected), "Inspector asset and Project highlight refer to the same entry");
                    });
                    Next(51);
                }
                break;
            case 51:
                if (_htFrame < 3) break;
                Select(Scene.Find("Hero Torus"));
                Next(52);
                break;
            case 52:
                if (_htFrame < 3) break;
                {
                    HtCheck(SelectedAsset == null && SelectedObject != null && SelectedObject.Name == "Hero Torus", "selecting an object closes the asset inspector");
                    if (!Panels.TryGetPingButtonRect("material", out var matPing)) { HtCheck(false, "inspector Material field locate button rect available"); Next(99); break; }
                    // browse away first: the ping from the Inspector slot must switch back to Project ▸ Assets/Materials
                    Dock.Activate("console");
                    ProjectFolder = "Assets/Models"; ProjectSearch = "zzz";
                    HtClick(matPing.center, () =>
                    {
                        var copper = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Copper");
                        HtCheck(ProjectSelected != null && ReferenceEquals(ProjectSelected, copper), "clicking the locate button on the Material slot in the Inspector pings the asset in the Project panel");
                        HtCheck(ProjectFolder == "Assets/Materials" && ProjectSearch == "", $"ping switches the Project panel to the asset's folder and clears the search (folder={ProjectFolder})");
                        HtCheck(Dock.TryGetPanelContentRect("project", out _, true), "ping activates the Project panel tab even when another tab was showing");
                        HtCheck(SelectedAsset == null && SelectedObject != null && SelectedObject.Name == "Hero Torus", "ping from the Inspector leaves the Inspector on the object");
                        HtCheck(PingEntry != null && PingEntry.Name == "Copper" && Time - PingStart < PingDuration, "ping highlight flash is running");
                    });
                    Next(53);
                }
                break;
            case 53:
                if (_htFrame < 3) break;
                {
                    var copper = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Copper");
                    HtCheck(Panels.TryGetProjectCellRect(copper, out _), "ping scrolls the asset's cell into view in the Project grid");
                    Next(54);
                }
                break;
            case 54:
                if (_htFrame < 2) break;
                {
                    if (!Panels.TryGetPingButtonRect("mesh", out var meshPing)) { HtCheck(false, "inspector Mesh field locate button rect available"); Next(99); break; }
                    HtClick(meshPing.center, () =>
                    {
                        var torus = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Torus");
                        HtCheck(ProjectSelected != null && ReferenceEquals(ProjectSelected, torus), "clicking the locate button on the Mesh slot pings the mesh asset (Torus)");
                        HtCheck(SelectedObject != null && SelectedObject.Name == "Hero Torus" && SelectedAsset == null, "mesh slot ping keeps the Inspector on the object");
                    });
                    Next(55);
                }
                break;
            case 55:
                if (_htFrame < 3) break;
                Next(56);
                break;

            // ============================================================ 23. Inspector dropdowns (Tag / Layer): open popup and pick an item
            case 56:
                if (_htFrame < 3) break;
                {
                    var hero = Scene.Find("Hero Torus");
                    if (hero != null) { hero.Tag = "Untagged"; hero.Layer = 0; Select(hero); }
                    ProjectSearch = "";
                    Input.SetMouse(new Vector2(8, 8));
                    Next(57);
                }
                break;
            case 57:
                if (_htFrame < 3) break;
                {
                    if (!Gui.TryGetDropdownRect("go-tag", out var dd)) { HtCheck(false, "Tag dropdown rect available"); Next(99); break; }
                    HtClick(dd.center, () =>
                    {
                        HtCheck(Gui.PopupOpen, "clicking the Tag dropdown opens its popup");
                        if (!Gui.TryGetDropdownItemRect("go-tag", 1, out var item)) { HtCheck(false, "dropdown item rect available"); Next(99); return; }
                        HtClick(item.center, () =>
                        {
                            var h = Scene.Find("Hero Torus");
                            HtCheck(h != null && h.Tag == "Respawn", $"picking the second Tag dropdown item applies it (tag={h?.Tag})");
                            HtCheck(!Gui.PopupOpen, "dropdown popup closes after picking an item");
                        });
                    });
                    Next(58);
                }
                break;
            case 58:
                if (_htFrame < 3) break;
                {
                    var h = Scene.Find("Hero Torus");
                    HtCheck(h != null && h.Tag == "Respawn" && !Gui.PopupOpen, "Tag dropdown selection persisted");
                    if (!Gui.TryGetDropdownRect("go-layer", out var dd)) { HtCheck(false, "Layer dropdown rect available"); Next(99); break; }
                    HtClick(dd.center, () =>
                    {
                        HtCheck(Gui.PopupOpen, "clicking the Layer dropdown opens its popup");
                        if (!Gui.TryGetDropdownItemRect("go-layer", 2, out var item)) { HtCheck(false, "layer dropdown item rect available"); Next(99); return; }
                        HtClick(item.center, () =>
                        {
                            var h2 = Scene.Find("Hero Torus");
                            HtCheck(h2 != null && h2.Layer == 2, $"picking the third Layer dropdown item applies it (layer={h2?.Layer})");
                        });
                    });
                    Next(59);
                }
                break;
            case 59:
                if (_htFrame < 3) break;
                HtCheck(!Gui.PopupOpen, "Layer dropdown popup closed");
                if (Scene.Find("Hero Torus") is GameObject hh) { hh.Tag = "Untagged"; hh.Layer = 0; }
                Next(60);
                break;

            // ============================================================ 24. Inspector asset slot = dropdown picker (choose another material / None), undo, locate row
            case 60:
                if (_htFrame < 3) break;
                {
                    var hero = Scene.Find("Hero Torus");
                    if (hero != null) Select(hero);
                    _htMatGuid0 = hero != null ? hero.GetComponent<MeshRenderer>()?.MaterialGuid ?? "" : "";
                    Input.SetMouse(new Vector2(8, 8));
                    Next(61);
                }
                break;
            case 61:
                if (_htFrame < 3) break;
                {
                    if (!Panels.TryGetObjectFieldRect("material", out var mf)) { HtCheck(false, "Material field rect available"); Next(99); break; }
                    HtClick(mf.center, () =>
                    {
                        HtCheck(Gui.PopupOpen, "clicking the Material slot opens its asset picker dropdown");
                        HtCheck(Panels.TryGetAssetPickerItemRect("material", "@locate", out _), "picker offers a 'Locate in Project' row for the current asset");
                        if (!Panels.TryGetAssetPickerItemRect("material", "Gold", out var goldItem)) { HtCheck(false, "picker lists the Gold material"); Next(99); return; }
                        HtClick(goldItem.center, () =>
                        {
                            var goldE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                            var mr = Scene.Find("Hero Torus")?.GetComponent<MeshRenderer>();
                            HtCheck(mr != null && mr.MaterialGuid == goldE.Guid, "choosing 'Gold' from the dropdown assigns that material to the object");
                            HtCheck(!Gui.PopupOpen, "asset picker dropdown closes after choosing an item");
                        });
                    });
                    Next(62);
                }
                break;
            case 62:
                if (_htFrame < 3) break;
                {
                    var goldE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                    HtCheck(Scene.Find("Hero Torus") is GameObject h62 && h62.GetComponent<MeshRenderer>().MaterialGuid == goldE.Guid, "Gold material stays assigned after the picker closes");
                    Next(63);
                }
                break;
            case 63:
                if (_htFrame < 2) break;
                UndoAction();
                Next(64);
                break;
            case 64:
                if (_htFrame < 4) break;
                HtCheck(Scene.Find("Hero Torus") is GameObject h64 && h64.GetComponent<MeshRenderer>().MaterialGuid == _htMatGuid0, "undo restores the previously assigned material");
                Next(65);
                break;
            case 65:
                if (_htFrame < 3) break;
                {
                    if (Scene.Find("Hero Torus") is GameObject hero) Select(hero);
                    if (!Panels.TryGetObjectFieldRect("material", out var mf)) { HtCheck(false, "Material field rect available again"); Next(99); break; }
                    HtClick(mf.center, () =>
                    {
                        if (!Panels.TryGetAssetPickerItemRect("material", "None (Material)", out var noneItem)) { HtCheck(false, "picker lists the None row"); Next(99); return; }
                        HtClick(noneItem.center, () =>
                        {
                            var mr = Scene.Find("Hero Torus")?.GetComponent<MeshRenderer>();
                            HtCheck(mr != null && mr.MaterialGuid == "", "choosing 'None (Material)' clears the material slot");
                        });
                    });
                    Next(66);
                }
                break;
            case 66:
                if (_htFrame < 3) break;
                UndoAction();
                Next(67);
                break;
            case 67:
                if (_htFrame < 4) break;
                HtCheck(Scene.Find("Hero Torus") is GameObject h67 && h67.GetComponent<MeshRenderer>().MaterialGuid == _htMatGuid0, "undo restores the material after choosing None");
                Next(68);
                break;
            case 68:
                if (_htFrame < 3) break;
                {
                    if (Scene.Find("Hero Torus") is GameObject hero) Select(hero);
                    if (!Panels.TryGetObjectFieldRect("material", out var mf)) { HtCheck(false, "Material field rect available for locate row test"); Next(99); break; }
                    HtClick(mf.center, () =>
                    {
                        if (!Panels.TryGetAssetPickerItemRect("material", "@locate", out var locateRow)) { HtCheck(false, "picker locate row available"); Next(99); return; }
                        HtClick(locateRow.center, () =>
                        {
                            var copper = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Copper");
                            HtCheck(ProjectSelected != null && ReferenceEquals(ProjectSelected, copper) && PingEntry == copper, "the picker's 'Locate in Project' row pings the current asset");
                            HtCheck(SelectedObject != null && SelectedObject.Name == "Hero Torus" && SelectedAsset == null, "locating from the picker keeps the Inspector on the object");
                        });
                    });
                    Next(69);
                }
                break;
            case 69:
                if (_htFrame < 3) break;
                Next(99);
                break;

            // ============================================================ done
            case 99:
                if (_htFrame < 2) break;
                Debug.Log(_htFails == 0 ? "HIERTEST RESULT: PASS" : $"HIERTEST RESULT: FAIL ({_htFails})");
                _window.Close();
                break;
        }
    }

    Vector3 _htSubPos, _htSubPos2;
    string _htMatGuid0 = "";
    float _htBarY0, _htBarX;
}
