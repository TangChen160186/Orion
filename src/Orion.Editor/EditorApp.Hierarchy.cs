using System.Text.Json.Nodes;
using Orion.Assets;
using Orion.UI;

namespace Orion.Editor;

/// <summary>
/// Unity-style Hierarchy operations: multi-selection (ctrl / shift / select all), inline rename, copy / cut / paste,
/// drag &amp; drop reparent + sibling reorder, create objects (root or child), active toggle, expand / collapse and keyboard navigation.
/// </summary>
public sealed partial class EditorApp
{
    // ================================================================== hierarchy state
    public bool SceneCollapsed;                     // scene header foldout collapsed
    public GameObject RenamingObject;               // object currently being renamed inline
    public string RenameText = "";
    public GameObject HierDragCand;                 // row pressed; drag not armed until the pointer moves past the threshold
    public GameObject HierDragGo;                   // primary object being dragged
    public bool HierDragActive;                     // true once the drag threshold was crossed
    public bool TestHoldCtrl, TestHoldShift;        // synthetic modifier injection for automated tests
    public GameObject LastPasted { get; private set; }
    public bool HierarchyRevealPending;             // scroll the primary selection into view on the next hierarchy draw

    GameObject _hierAnchor;                         // shift-click range anchor
    readonly List<string> _clipboardJson = new();
    public bool HasClipboard => _clipboardJson.Count > 0;

    // ================================================================== expand / collapse
    public bool IsCollapsed(GameObject go) => go != null && Collapsed.Contains(go.InstanceId);

    public void ExpandAncestors(GameObject go)
    {
        if (go == null) return;
        SceneCollapsed = false;
        for (var p = go.Transform.Parent; p != null; p = p.Parent) Collapsed.Remove(p.GameObject.InstanceId);
    }

    public void SetCollapsed(GameObject go, bool collapsed)
    {
        if (go == null || go.IsDestroyed) return;
        if (collapsed) Collapsed.Add(go.InstanceId); else Collapsed.Remove(go.InstanceId);
    }

    public void ToggleCollapsed(GameObject go) => SetCollapsed(go, !IsCollapsed(go));

    /// <summary>Sets the collapsed state of all descendants of go (leaves are skipped).</summary>
    public void SetCollapsedRecursive(GameObject go, bool collapsed)
    {
        if (go == null) return;
        foreach (var ch in go.Transform.Children)
        {
            var cgo = ch.GameObject;
            if (cgo.Transform.ChildCount == 0) continue;
            SetCollapsed(cgo, collapsed);
            SetCollapsedRecursive(cgo, collapsed);
        }
    }

    /// <summary>Alt+click on a foldout: expands the whole subtree when collapsed, otherwise collapses all descendants.</summary>
    public void ToggleCollapsedRecursive(GameObject go)
    {
        if (go == null || go.Transform.ChildCount == 0) return;
        bool expand = IsCollapsed(go);
        SetCollapsed(go, !expand);
        SetCollapsedRecursive(go, !expand);
    }

    public void ExpandRecursive(GameObject go)
    {
        if (go == null) return;
        Collapsed.Remove(go.InstanceId);
        foreach (var ch in go.Transform.Children) ExpandRecursive(ch.GameObject);
    }

    public void CollapseRecursive(GameObject go)
    {
        if (go == null) return;
        if (go.Transform.ChildCount > 0) Collapsed.Add(go.InstanceId);
        SetCollapsedRecursive(go, true);
    }

    public void ExpandAll()
    {
        Collapsed.Clear();
        SceneCollapsed = false;
    }

    public void CollapseAll()
    {
        Collapsed.Clear();
        if (Scene == null) return;
        foreach (var go in Scene.AllGameObjects())
            if (go.Transform.ChildCount > 0) Collapsed.Add(go.InstanceId);
    }

    // ================================================================== selection
    /// <summary>Replaces the selection with a set of objects; primary is the inspector target (last one by default).</summary>
    public void SelectMany(IEnumerable<GameObject> gos, GameObject primary = null)
    {
        Selection.Clear();
        foreach (var g in gos) if (g != null && !g.IsDestroyed && !Selection.Contains(g)) Selection.Add(g);
        SelectedAsset = null;
        GameObject p = primary != null && Selection.Contains(primary) ? primary : (Selection.Count > 0 ? Selection[^1] : null);
        SelectedObject = p;
        _hierAnchor = p;
        if (p != null) ExpandAncestors(p);
        HierarchyRevealPending = p != null;
    }

    /// <summary>Ctrl+click: adds or removes one object from the current selection.</summary>
    public void ToggleSelection(GameObject go)
    {
        if (go == null || go.IsDestroyed) return;
        SelectedAsset = null;
        if (Selection.Contains(go))
        {
            Selection.Remove(go);
            if (SelectedObject == go) SelectedObject = Selection.Count > 0 ? Selection[^1] : null;
            if (_hierAnchor == go) _hierAnchor = SelectedObject;
        }
        else
        {
            Selection.Add(go);
            SelectedObject = go;
            _hierAnchor = go;
            ExpandAncestors(go);
            HierarchyRevealPending = true;
        }
    }

    /// <summary>Shift+click / Shift+Arrow: selects the visible range between the anchor and go.</summary>
    public void SelectRangeTo(GameObject go)
    {
        if (go == null || go.IsDestroyed) return;
        var order = VisibleHierarchy;
        int b = order.IndexOf(go);
        if (b < 0) return;
        int a = _hierAnchor != null ? order.IndexOf(_hierAnchor) : -1;
        if (a < 0 && SelectedObject != null) a = order.IndexOf(SelectedObject);
        if (a < 0) { Select(go); return; }
        var savedAnchor = _hierAnchor;
        int lo = Math.Min(a, b), hi = Math.Max(a, b);
        var range = new List<GameObject>(hi - lo + 1);
        for (int i = lo; i <= hi; i++) range.Add(order[i]);
        SelectMany(range, go);
        _hierAnchor = savedAnchor;
        HierarchyRevealPending = false;
    }

    public void SelectAll()
    {
        if (Scene == null) return;
        var all = VisibleHierarchy.Count > 0 ? new List<GameObject>(VisibleHierarchy) : Scene.AllGameObjects().ToList();
        if (all.Count == 0) return;
        SelectMany(all, SelectedObject != null && all.Contains(SelectedObject) ? SelectedObject : all[0]);
    }

    public void SelectChildren(GameObject go)
    {
        if (go == null) return;
        var kids = go.Transform.Children.Select(c => c.GameObject).ToList();
        if (kids.Count == 0) return;
        SelectMany(kids, kids[0]);
    }

    public void SelectDescendants(GameObject go)
    {
        if (go == null) return;
        var list = new List<GameObject>();
        void Walk(Transform t) { foreach (var c in t.Children) { list.Add(c.GameObject); Walk(c); } }
        Walk(go.Transform);
        if (list.Count == 0) return;
        SelectMany(list, list[0]);
    }

    // ================================================================== rename
    public void StartRename(GameObject go)
    {
        if (go == null || go.IsDestroyed || Playing) return;
        CommitRename();
        RenamingObject = go; RenameText = go.Name;
        if (!Selection.Contains(go)) Select(go); else { SelectedObject = go; SelectedAsset = null; }
        ExpandAncestors(go);
        HierarchyRevealPending = true;
        Gui.BeginTextEdit("hier-rename", RenameText);
    }

    /// <summary>Applies an inline rename (if any) and closes the inline editor.</summary>
    public void CommitRename()
    {
        if (RenamingObject == null) return;
        var go = RenamingObject;
        RenamingObject = null;
        Gui.CancelEdit();
        if (go != null && !go.IsDestroyed && !string.IsNullOrWhiteSpace(RenameText))
        {
            string nm = RenameText.Trim();
            if (nm != go.Name) { SetUndoLabel("Rename " + go.Name); go.SetName(nm); Scene.MarkChanged(); }
        }
    }

    // ================================================================== active toggle
    public void ToggleActive(GameObject go)
    {
        if (go == null || go.IsDestroyed) return;
        SetUndoLabel((go.ActiveSelf ? "Deactivate " : "Activate ") + go.Name);
        go.ActiveSelf = !go.ActiveSelf;
        Scene.MarkChanged();
    }

    // ================================================================== clipboard
    public void CopySelected()
    {
        var tops = TopMostObjects(Selection.Count > 0 ? Selection : (SelectedObject != null ? new List<GameObject> { SelectedObject } : new List<GameObject>()));
        if (tops.Count == 0) return;
        _clipboardJson.Clear();
        foreach (var go in tops) _clipboardJson.Add(SceneSerializer.SaveGameObject(go).ToJsonString());
        Debug.Log($"Copied {tops.Count} object(s): " + string.Join(", ", tops.Select(t => t.Name)));
    }

    public void CutSelected()
    {
        if (SelectedObject == null || Playing) return;
        CopySelected();
        var tops = TopMostObjects(Selection.Count > 0 ? Selection : new List<GameObject> { SelectedObject });
        if (tops.Count == 0) return;
        SetUndoLabel(tops.Count > 1 ? $"Cut {tops.Count} objects" : "Cut " + tops[0].Name);
        Deselect();
        foreach (var go in tops) Scene.Destroy(go);
    }

    string UniqueName(GameObject parent, string baseName)
    {
        bool Exists(string n) => parent == null ? Scene.Roots.Any(r => r.Name == n) : parent.Transform.Children.Any(c => c.Name == n);
        if (!Exists(baseName)) return baseName;
        for (int i = 1; ; i++) { string cand = $"{baseName} ({i})"; if (!Exists(cand)) return cand; }
    }

    /// <summary>Pastes the clipboard as children of <paramref name="parent"/> (root when null). When <paramref name="after"/> is given the copies are inserted right after it as siblings.</summary>
    public void PasteClipboard(GameObject parent, GameObject after = null)
    {
        if (_clipboardJson.Count == 0 || Scene == null || Playing) return;
        if (parent != null && (parent.IsDestroyed || !parent)) parent = null;
        if (after != null && !after) after = null;
        if (after != null) parent = after.Transform.Parent?.GameObject;
        SetUndoLabel(parent != null ? "Paste As Child" : "Paste");
        int insertAt = after != null ? SiblingIndexIn(parent, after) + 1 : -1;
        var pasted = new List<GameObject>();
        foreach (var json in _clipboardJson)
        {
            if (JsonNode.Parse(json) is not JsonObject jo) continue;
            var go = SceneSerializer.LoadGameObject(jo);
            go.SetName(UniqueName(parent, go.Name));
            if (parent != null) go.Transform.SetParent(parent.Transform, false);
            else Scene.RegisterRoot(go);
            Scene.AssignSceneRecursive(go);
            pasted.Add(go);
        }
        if (pasted.Count == 0) return;
        if (insertAt >= 0)
        {
            foreach (var g in pasted)
            {
                if (parent == null)
                {
                    Scene.Roots.Remove(g);
                    Scene.Roots.Insert(Math.Min(insertAt, Scene.Roots.Count), g);
                }
                else g.Transform.SetSiblingIndex(Math.Min(insertAt, parent.Transform.ChildCount - 1));
                insertAt++;
            }
        }
        if (parent != null) Collapsed.Remove(parent.InstanceId);
        Scene.MarkChanged();
        SelectMany(pasted, pasted[^1]);
        LastPasted = pasted[^1];
        Debug.Log($"Pasted {pasted.Count} object(s)");
    }

    public void PasteAfter(GameObject go) => PasteClipboard(go?.Transform.Parent?.GameObject, go);

    /// <summary>Default paste (Ctrl+V / Edit ▸ Paste / hierarchy context menu "Paste"): pastes the clipboard into the selected
    /// GameObject's children; pastes at the scene root when nothing is selected.</summary>
    public void PasteIntoSelection()
    {
        var sel = SelectedObject != null && !SelectedObject.IsDestroyed ? SelectedObject : null;
        PasteClipboard(sel);
    }

    // ================================================================== create (root or child)
    public GameObject CreateEmptyObject(GameObject parent = null)
    {
        if (parent != null && !parent) parent = null;
        SetUndoLabel("Create GameObject");
        var go = Scene.CreateGameObject("GameObject", parent?.Transform);
        if (parent != null) Collapsed.Remove(parent.InstanceId);
        ExpandAncestors(go);
        Select(go);
        return go;
    }

    public GameObject CreatePrimitiveObject(string meshName, string materialName, string name, GameObject parent = null)
    {
        if (parent != null && !parent) parent = null;
        SetUndoLabel("Create " + name);
        var go = Scene.CreateGameObject(name, parent?.Transform);
        go.AddComponent(new MeshFilter { MeshGuid = GuidOf(meshName) });
        go.AddComponent(new MeshRenderer { MaterialGuid = GuidOf(materialName) });
        if (parent == null && SceneCam != null)
            go.Transform.LocalPosition = _camTarget + SceneCam.Transform.Forward * MathF.Min(_camDist * 0.45f, 4f);
        if (parent != null) Collapsed.Remove(parent.InstanceId);
        ExpandAncestors(go);
        Select(go);
        return go;
    }

    public GameObject CreateLightObject(LightType type, GameObject parent = null)
    {
        if (parent != null && !parent) parent = null;
        string name = type == LightType.Directional ? "Directional Light" : type == LightType.Point ? "Point Light" : "Spot Light";
        SetUndoLabel("Create " + name);
        var go = Scene.CreateGameObject(name, parent?.Transform);
        if (parent == null)
        {
            go.Transform.LocalPosition = _camTarget + new Vector3(0.6f, 2.4f, -1.2f);
            if (type == LightType.Directional) go.Transform.LocalRotation = Quaternion.Euler(48, -34, 0);
            else if (type == LightType.Spot) go.Transform.LocalRotation = Quaternion.Euler(58, -10, 0);
        }
        go.AddComponent(new Light
        {
            Type = type,
            Color = type == LightType.Directional ? new Color(1f, 0.95f, 0.86f) : new Color(1f, 0.85f, 0.65f),
            Intensity = type == LightType.Directional ? 3.0f : type == LightType.Point ? 9f : 40f,
            Range = 10f,
            CastShadows = type == LightType.Directional
        });
        if (parent != null) Collapsed.Remove(parent.InstanceId);
        ExpandAncestors(go);
        Select(go);
        return go;
    }

    public GameObject CreateCameraObject(GameObject parent = null)
    {
        if (parent != null && !parent) parent = null;
        SetUndoLabel("Create Camera");
        var go = Scene.CreateGameObject("Camera", parent?.Transform);
        if (parent == null)
        {
            go.Transform.LocalPosition = _camTarget + new Vector3(0, 0.8f, -3.5f);
            go.Transform.LocalRotation = Quaternion.LookRotation((_camTarget - go.Transform.LocalPosition).normalized);
        }
        go.AddComponent(new Camera());
        if (parent != null) Collapsed.Remove(parent.InstanceId);
        ExpandAncestors(go);
        Select(go);
        return go;
    }

    // ================================================================== reparent / reorder
    public static bool IsDescendantOf(GameObject go, GameObject ancestor)
    {
        if (go == null || ancestor == null) return false;
        for (var t = go.Transform.Parent; t != null; t = t.Parent) if (t.GameObject == ancestor) return true;
        return false;
    }

    /// <summary>A set of objects reduced to those that are not nested inside another object of the set.</summary>
    public List<GameObject> TopMostObjects(IEnumerable<GameObject> list)
    {
        var src = new List<GameObject>();
        foreach (var g in list) if (g != null && !g.IsDestroyed && !src.Contains(g)) src.Add(g);
        var res = new List<GameObject>();
        foreach (var g in src)
        {
            bool nested = false;
            for (var t = g.Transform.Parent; t != null; t = t.Parent) if (src.Contains(t.GameObject)) { nested = true; break; }
            if (!nested) res.Add(g);
        }
        return res;
    }

    public int SiblingIndexIn(GameObject parent, GameObject go)
    {
        if (go == null) return 0;
        if (parent == null) return Math.Max(0, Scene.Roots.IndexOf(go));
        return go.Transform.GetSiblingIndex();
    }

    /// <summary>True when go may become a child of newParent (cannot parent to itself or into its own subtree).</summary>
    public bool CanMoveTo(GameObject go, GameObject newParent)
    {
        if (go == null || go.IsDestroyed) return false;
        if (newParent == null) return true;
        if (newParent == go || newParent.IsDestroyed || IsDescendantOf(newParent, go)) return false;
        return true;
    }

    /// <summary>
    /// Reparents / reorders objects keeping their world transform. <paramref name="insertIndex"/> is the sibling position in the destination
    /// (counted before the moved objects are removed, so dropping "before row k" can be passed straight in); -1 appends at the end.
    /// </summary>
    public void MoveObjects(IReadOnlyList<GameObject> gos, GameObject newParent, int insertIndex)
    {
        var list = TopMostObjects(gos);
        if (list.Count == 0) return;
        if (newParent != null && !newParent) newParent = null;
        // reject invalid targets (self / descendants)
        foreach (var g in list) if (!CanMoveTo(g, newParent)) return;
        SetUndoLabel(list.Count == 1 ? "Move " + list[0].Name : $"Move {list.Count} objects");

        if (newParent == null)
        {
            if (insertIndex < 0) insertIndex = Scene.Roots.Count;
            foreach (var g in list) { int idx = Scene.Roots.IndexOf(g); if (idx >= 0 && idx < insertIndex) insertIndex--; }
            foreach (var g in list) Scene.Roots.Remove(g);
            insertIndex = Mathf.Clamp(insertIndex, 0, Scene.Roots.Count);
            foreach (var g in list)
            {
                g.Transform.SetParent(null, true);
                Scene.Roots.Insert(Math.Min(insertIndex++, Scene.Roots.Count), g);
            }
        }
        else
        {
            var pt = newParent.Transform;
            if (insertIndex < 0) insertIndex = pt.ChildCount;
            foreach (var g in list) if (g.Transform.Parent == pt) { int idx = g.Transform.GetSiblingIndex(); if (idx < insertIndex) insertIndex--; }
            insertIndex = Mathf.Clamp(insertIndex, 0, pt.ChildCount);
            foreach (var g in list)
            {
                g.Transform.SetParent(pt, true);
                g.Transform.SetSiblingIndex(Math.Min(insertIndex++, pt.ChildCount - 1));
            }
        }
        foreach (var g in list) Scene.AssignSceneRecursive(g);
        Scene.MarkChanged();
    }

    // ================================================================== keyboard navigation
    public void HierMoveSelection(int delta)
    {
        var order = VisibleHierarchy;
        if (order.Count == 0) return;
        int idx = SelectedObject != null ? order.IndexOf(SelectedObject) : -1;
        if (idx < 0) idx = delta >= 0 ? 0 : order.Count - 1;
        else idx = Mathf.Clamp(idx + delta, 0, order.Count - 1);
        var go = order[idx];
        if (Input.Shift) SelectRangeTo(go); else Select(go);
        HierarchyRevealPending = true;
    }

    public void HierSelectEdge(bool last)
    {
        var order = VisibleHierarchy;
        if (order.Count == 0) return;
        var go = last ? order[^1] : order[0];
        if (Input.Shift) SelectRangeTo(go); else Select(go);
        HierarchyRevealPending = true;
    }

    public void HierExpandOrChild()
    {
        var go = SelectedObject;
        if (go == null) { if (VisibleHierarchy.Count > 0) Select(VisibleHierarchy[0]); return; }
        if (go.Transform.ChildCount == 0) return;
        if (IsCollapsed(go)) { SetCollapsed(go, false); HierarchyRevealPending = true; }
        else Select(go.Transform.GetChild(0).GameObject);
    }

    public void HierCollapseOrParent()
    {
        var go = SelectedObject;
        if (go == null) return;
        if (go.Transform.ChildCount > 0 && !IsCollapsed(go)) { SetCollapsed(go, true); return; }
        var p = go.Transform.Parent;
        if (p != null) Select(p.GameObject);
    }
}
