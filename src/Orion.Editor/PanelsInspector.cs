using System.Globalization;
using Orion.Assets;
using Orion.Rendering;
using Orion.UI;

namespace Orion.Editor;

public static partial class Panels
{
    public const int MultiTransformKey = -101; // collapse key for the shared Transform section of the multi-object inspector
    static readonly Dictionary<string, Rect> _assetPickerThumbs = new();
    /// <summary>Screen rect of the thumbnail preview inside an asset picker row (label = asset name / "None (…)" ) while the picker is open.</summary>
    public static bool TryGetAssetPickerThumbRect(string fieldId, string label, out Rect rect)
    {
        rect = default;
        return fieldId != null && label != null && _assetPickerThumbs.TryGetValue(fieldId + "|" + label, out rect);
    }

    static void ToggleProp(Rect r, Func<bool> get, Action<bool> set)
    {
        bool v = get();
        if (Gui.Toggle(r, ref v)) set(v);
    }

    static readonly string[] AddComponentNames = { "Mesh Renderer", "Mesh Filter", "Skinned Mesh Renderer", "Light", "Camera", "Animator", "Two Bone IK", "Look At IK", "Multi Bone IK", "Foot Grounder", "LOD Group", "Decal", "Particle System", "Spring Bones", "Ragdoll", "Rigidbody", "Box Collider", "Sphere Collider", "Capsule Collider", "Mesh Collider" };

    // geometry caches for the automated regression test (cell rects of the Project grid, inspector object-field rects)
    static readonly Dictionary<AssetEntry, Rect> _projectCells = new();
    static readonly Dictionary<string, Rect> _objectFieldRects = new();
    public static bool TryGetProjectCellRect(AssetEntry e, out Rect rect)
    {
        rect = default;
        return e != null && _projectCells.TryGetValue(e, out rect);
    }
    public static bool TryGetObjectFieldRect(string id, out Rect rect) => _objectFieldRects.TryGetValue(id, out rect);

    // header-bar rects of the Inspector sections as drawn on the last frame ("transform", "comp:<Title>", "multi:transform", "multi:comp:<Title>")
    static readonly Dictionary<string, Rect> _inspectorHeaderRects = new();
    public static bool TryGetInspectorHeaderRect(string key, out Rect rect) => _inspectorHeaderRects.TryGetValue(key, out rect);

    // ================================================================== project / console panel roots (docked via DockManager)
    public static void DrawProjectPanelRoot(EditorApp app, Rect r)
    {
        PanelFrame(r, Theme.BgPanel);
        var body = new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2);
        DrawProjectPanel(app, body);
    }

    public static void DrawConsolePanelRoot(EditorApp app, Rect r)
    {
        PanelFrame(r, Theme.BgPanel);
        var body = new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2);
        DrawConsolePanel(app, body);
    }

    static void DrawProjectPanel(EditorApp app, Rect body)
    {
        D.Rect(body, Theme.BgPanel);
        // ---- folder tree
        float treeW = 148;
        var tree = new Rect(body.x, body.y, treeW, body.height);
        D.Rect(tree, Color.Hex(0x262626));
        D.Rect(new Rect(tree.xMax - 1, tree.y, 1, tree.height), Theme.Border);
        var folders = new List<AssetEntry>();
        folders.Add(AssetDatabase.GetEntryByPath("Assets"));
        foreach (var e in AssetDatabase.Entries)
            if (e.IsFolder && e.RelativePath.StartsWith("Assets/") && e.RelativePath != "Assets") folders.Add(e);
        folders = folders.Where(f => f != null).OrderBy(f => f.RelativePath).ToList();
        float scroll = Gui.BeginScroll("proj-tree", tree, folders.Count * 19 + 8);
        float fy = tree.y + 4 - scroll;
        for (int i = 0; i < folders.Count; i++)
        {
            var f = folders[i];
            var row = new Rect(tree.x + 1, fy + i * 19, tree.width - 2, 19);
            bool sel = app.ProjectFolder == f.RelativePath;
            bool hover = Gui.Hover(row);
            if (sel) D.Rect(row, Theme.Selection);
            else if (hover) D.Rect(row, new Color(1, 1, 1, 0.05f));
            int depth = f.RelativePath.Count(ch => ch == '/');
            float ix = row.x + 6 + (depth - 1) * 11;
            Icons.Folder(new Rect(ix, row.y + 2, 15, 15), sel ? Color.white : Color.Hex(0xB9B9B9));
            Gui.LabelClipped(new Rect(ix + 19, row.y, row.width - (ix - row.x) - 22, row.height), f.Name, sel ? Theme.SelectionText : Theme.Text, TextAlign.Left, 11);
            if (hover && In.LeftPressed) { Gui.Pressed(row); app.ProjectFolder = f.RelativePath; }
        }
        Gui.EndScroll("proj-tree", tree);

        // ---- right side
        float gx = tree.xMax + 1;
        var right = new Rect(gx, body.y, body.xMax - gx, body.height);
        var topRow = new Rect(right.x + 4, right.y + 4, right.width - 8, 20);
        var searchR = new Rect(topRow.x, topRow.y, 168, 20);
        Gui.TextField(searchR, ref app.ProjectSearch, "Search");
        Gui.Label(new Rect(topRow.x + 176, topRow.y, topRow.width - 176, 20), app.ProjectFolder, Theme.TextDim, TextAlign.Right, 11);

        var grid = new Rect(right.x, right.y + 28, right.width, right.height - 28 - 20);
        string filter = (app.ProjectSearch ?? "").Trim();
        var entries = AssetDatabase.GetChildren(app.ProjectFolder).Where(e => filter.Length == 0 || e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        int cols = Math.Max(1, (int)((grid.width - 8) / 82f));
        int rows = (entries.Count + cols - 1) / cols;
        float contentH = rows * 92 + 12;
        float gscroll = Gui.BeginScroll("proj-grid", grid, contentH);
        _projectCells.Clear();

        // reveal the highlighted / pinged asset: scroll its cell row into view when requested
        int revealIdx = app.ProjectSelected != null ? entries.FindIndex(x => ReferenceEquals(x, app.ProjectSelected)) : -1;
        if (revealIdx < 0 && app.PingEntry != null) revealIdx = entries.FindIndex(x => ReferenceEquals(x, app.PingEntry));
        if (revealIdx >= 0 && app.ProjectRevealPending)
        {
            float top = 6f + (revealIdx / cols) * 92f, bottom = top + 88f;
            float sy = Gui.GetScroll("proj-grid").Y;
            if (top - 4f < sy) Gui.SetScrollY("proj-grid", top - 4f);
            else if (bottom + 4f > sy + grid.height) Gui.SetScrollY("proj-grid", bottom + 4f - grid.height);
            gscroll = Gui.GetScroll("proj-grid").Y;
        }
        app.ProjectRevealPending = false;

        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int cx = i % cols, cy = i / cols;
            var cell = new Rect(grid.x + 4 + cx * 82, grid.y + 6 + cy * 92 - gscroll, 78, 88);
            if (cell.yMax < grid.y - 2 || cell.y > grid.yMax + 2) continue;
            _projectCells[e] = cell;
            bool sel = app.ProjectSelected != null && ReferenceEquals(app.ProjectSelected, e);
            bool hover = Gui.Hover(cell);
            float pingT = app.PingProgress(e);
            bool pinging = pingT < 1f;
            if (sel) D.Rect(cell, Theme.Selection.WithAlpha(0.95f), 3f);
            else if (hover) D.Rect(cell, new Color(1, 1, 1, 0.06f), 3f);
            if (pinging)
            {
                // pulsing amber reveal flash around the pinged asset cell
                Color pc = Color.Hex(0xFFB347);
                float fade = 1f - pingT;
                float pulse = 0.65f + 0.35f * MathF.Sin(pingT * MathF.PI * 6f);
                D.Shadow(cell.Expand(2f), 4f, 9f, new Color(pc.r, pc.g, pc.b, 0.42f * fade * pulse));
                D.Border(cell.Expand(2.5f), new Color(pc.r, pc.g, pc.b, MathF.Min(1f, fade * 1.5f) * pulse), 5f, 2.6f);
            }
            var thumbR = new Rect(cell.x + 7, cell.y + 4, 64, 64);
            if (e.IsFolder)
            {
                Icons.Folder(new Rect(thumbR.x + 10, thumbR.y + 12, 44, 40), Color.Hex(0xC7B878));
            }
            else
            {
                int tid = app.GetThumbTextureId(e);
                if (tid >= 0) D.Image(thumbR, tid, Color.white, 3f);
                else
                {
                    Icons.Folder(new Rect(thumbR.x + 12, thumbR.y + 10, 40, 40), new Color(0, 0, 0, 0));
                    switch (e.Kind)
                    {
                        case AssetKind.Material: Icons.SphereOutline(new Rect(thumbR.x + 14, thumbR.y + 14, 36, 36), Color.Hex(0xA8BCD8), 2.0f); break;
                        case AssetKind.Animation: Icons.Curve(new Rect(thumbR.x + 8, thumbR.y + 16, 48, 32), Color.Hex(0xD8A64A)); break;
                        case AssetKind.Scene: Icons.CubeOutline(new Rect(thumbR.x + 14, thumbR.y + 14, 36, 36), Color.Hex(0x93A9C6), 2.0f); break;
                        case AssetKind.Texture: Icons.SphereOutline(new Rect(thumbR.x + 14, thumbR.y + 14, 36, 36), Color.Hex(0x8DBB8D), 2.0f); break;
                        case AssetKind.Shader: Icons.NodeGraph(new Rect(thumbR.x + 12, thumbR.y + 15, 40, 34), Color.Hex(0xE5A85C)); break;
                        case AssetKind.Controller: Icons.NodeGraph(new Rect(thumbR.x + 12, thumbR.y + 15, 40, 34), Color.Hex(0x54B45A)); break;
                        default: Icons.File(new Rect(thumbR.x + 14, thumbR.y + 10, 36, 44), Color.Hex(0xB0B0B0), Color.Hex(0x707070)); break;
                    }
                }
            }
            DrawWrappedName(new Rect(cell.x + 1, cell.y + 69, cell.width - 2, 20), e.Name, sel ? Theme.SelectionText : Theme.Text, 11);
            if (hover && In.LeftPressed)
            {
                Gui.Pressed(cell);
                app.SelectProjectAsset(e);          // single click: highlight in the asset panel only (Inspector unchanged)
                app.PrepareAssetDrag(e, In.MousePos);
                if (In.DoubleClick)
                {
                    // double click: enter folders / load scenes / open the asset in the Inspector
                    if (e.IsFolder) app.ProjectFolder = e.RelativePath;
                    else if (e.Kind == AssetKind.Scene) app.LoadScene(e.RelativePath);
                    else if (e.Kind == AssetKind.Animation)
                    {
                        // double click opens the Animation editor for the clip in its docked place (like every other panel)
                        app.OpenAnimationPanelFor(e, app.SelectedObject);
                        app.OpenAssetInspector(e);
                        app.Dock.OpenPanel("animation");
                        app.Dock.Activate("animation");
                    }
                    else if (e.Kind == AssetKind.Shader && e.Extension == ".shadergraph") { app.OpenAssetInspector(e); app.OpenShaderGraph(e); }
                    else if (e.Kind == AssetKind.Controller) { app.OpenAnimatorController(e); }
                    else app.OpenAssetInspector(e);
                }
            }
        }
        Gui.EndScroll("proj-grid", grid);

        // ---- bottom info strip
        var strip = new Rect(right.x, body.yMax - 20, right.width, 20);
        D.Rect(strip, Color.Hex(0x252525));
        D.Rect(new Rect(strip.x, strip.y, strip.width, 1), Theme.Border);
        if (app.ProjectSelected != null)
            Gui.LabelClipped(new Rect(strip.x + 6, strip.y, strip.width - 110, strip.height), app.ProjectSelected.RelativePath + "  (" + app.ProjectSelected.KindLabel + ")", Theme.Text, TextAlign.Left, 11);
        Gui.Label(new Rect(strip.xMax - 100, strip.y, 94, strip.height), entries.Count + (entries.Count == 1 ? " item" : " items"), Theme.TextDim, TextAlign.Right, 11);
    }

    static void DrawWrappedName(Rect r, string name, Color color, int size, int maxLines = 2)
    {
        if (string.IsNullOrEmpty(name)) return;
        float maxW = r.width - 2;
        var lines = new List<string>();
        string cur = "";
        foreach (char ch in name)
        {
            if (Gui.TextWidth(cur + ch, size) > maxW && cur.Length > 0) { lines.Add(cur); cur = ch.ToString(); if (lines.Count == maxLines) break; }
            else cur += ch;
        }
        if (lines.Count < maxLines && cur.Length > 0) lines.Add(cur);
        else if (lines.Count == maxLines && cur.Length > 0)
        {
            string last = lines[^1]; while (last.Length > 1 && Gui.TextWidth(last + "…", size) > maxW) last = last.Substring(0, last.Length - 1);
            lines[^1] = last + "…";
        }
        for (int i = 0; i < lines.Count; i++)
            Gui.Label(new Rect(r.x, r.y + i * 11, r.width, 12), lines[i], color, TextAlign.Center, size);
    }

    // ================================================================== console panel
    static void DrawConsolePanel(EditorApp app, Rect body)
    {
        D.Rect(body, Theme.BgPanel);
        var bar = new Rect(body.x, body.y, body.width, 24);
        D.Rect(bar, Color.Hex(0x333333));
        D.Rect(new Rect(bar.x, bar.yMax - 1, bar.width, 1), Theme.Border);
        if (Gui.Button(new Rect(bar.x + 5, bar.y + 3, 56, 18), "Clear")) Debug.Clear();
        var colR = new Rect(bar.x + 68, bar.y + 3, 14, 18);
        ToggleProp(colR, () => app.ConsoleCollapse, v => app.ConsoleCollapse = v);
        Gui.Label(new Rect(colR.xMax + 2, bar.y, 60, 24), "Collapse", Theme.Text, TextAlign.Left, 11);
        // counts right
        float rx = bar.xMax - 8;
        void Count(string label, int n, Color c, Action<Rect> icon)
        {
            float w = 14 + Gui.TextWidth(label + " " + n, 11) + 10;
            rx -= w;
            var ir = new Rect(rx, bar.y + 4, 15, 15);
            icon(ir);
            Gui.Label(new Rect(rx + 18, bar.y, w - 18, 24), n.ToString(), c, TextAlign.Left, 11);
        }
        Count("err", Debug.ErrorCount, Debug.ErrorCount > 0 ? Theme.Red : Theme.TextDim, r => Icons.Error(r, Debug.ErrorCount > 0 ? Color.Hex(0xD9534F) : Theme.TextDisabled));
        Count("warn", Debug.WarningCount, Debug.WarningCount > 0 ? Theme.Yellow : Theme.TextDim, r => Icons.Warning(r, Debug.WarningCount > 0 ? Color.Hex(0xD9B24C) : Theme.TextDisabled));
        Count("log", Debug.InfoCount, Theme.TextDim, r => Icons.Info(r, Color.Hex(0x8D8D8D)));

        var listR = new Rect(body.x, bar.yMax, body.width, body.yMax - bar.yMax - 20);
        var all = Debug.Entries;
        var shown = new List<(LogEntry e, int idx)>();
        if (app.ConsoleCollapse)
        {
            var seen = new HashSet<string>();
            for (int i = all.Count - 1; i >= 0; i--) if (seen.Add(all[i].Message)) shown.Add((all[i], i));
            shown.Reverse();
        }
        else for (int i = 0; i < all.Count; i++) shown.Add((all[i], i));

        float rowH = 19f;
        float scroll = Gui.BeginScroll("console", listR, shown.Count * rowH + 4);
        // stick to bottom when requested
        float contentH = shown.Count * rowH + 4;
        float y = listR.y + 2 - scroll;
        for (int i = 0; i < shown.Count; i++)
        {
            var (e, oi) = shown[i];
            var row = new Rect(listR.x, y + i * rowH, listR.width - 10, rowH);
            if (row.yMax < listR.y - 2 || row.y > listR.yMax + 2) continue;
            if (app.SelectedLog == oi) D.Rect(row, Theme.Selection);
            else D.Rect(row, (i & 1) == 0 ? Theme.BgRowEven : Theme.BgRowOdd);
            var ir = new Rect(row.x + 5, row.y + 2, 14, 14);
            if (e.Type == LogType.Error) Icons.Error(ir, Color.Hex(0xD9534F));
            else if (e.Type == LogType.Warning) Icons.Warning(ir, Color.Hex(0xD9B24C));
            else Icons.Info(ir, Color.Hex(0x8D8D8D));
            Gui.LabelClipped(new Rect(row.x + 24, row.y, row.width - 24 - 66, rowH), e.Message.Replace('\n', ' '), app.SelectedLog == oi ? Theme.SelectionText : (e.Type == LogType.Error ? Color.Hex(0xE89A95) : e.Type == LogType.Warning ? Color.Hex(0xE3CE8E) : Theme.Text), TextAlign.Left, 11);
            Gui.Label(new Rect(row.xMax - 64, row.y, 60, rowH), e.Time, Theme.TextDim, TextAlign.Right, 10);
            if (Gui.Hover(row) && In.LeftPressed) { Gui.Pressed(row); app.SelectedLog = oi; }
        }
        Gui.EndScroll("console", listR);

        var strip = new Rect(body.x, body.yMax - 20, body.width, 20);
        D.Rect(strip, Color.Hex(0x252525));
        D.Rect(new Rect(strip.x, strip.y, strip.width, 1), Theme.Border);
        string detail = "Select a log entry to view details.";
        if (app.SelectedLog >= 0 && app.SelectedLog < all.Count)
        {
            var e = all[app.SelectedLog];
            detail = string.IsNullOrEmpty(e.Stack) ? e.Message : e.Message + "  at " + e.Stack.Split('\n')[0].Trim();
        }
        Gui.LabelClipped(new Rect(strip.x + 6, strip.y, strip.width - 12, strip.height), detail, Theme.TextDim, TextAlign.Left, 11);
    }

    // ================================================================== inspector
    static void DrawInspector(EditorApp app, Rect r)
    {
        _objectFieldRects.Clear(); // field probe rects always describe the last drawn frame (hidden fields are removed)
        PanelFrame(r, Theme.BgPanel);
        var body = new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2);
        if (app.SelectedObject != null && app.Selection.Count > 1) DrawMultiInspector(app, body);
        else if (app.SelectedObject != null) DrawObjectInspector(app, body);
        else if (app.SelectedAsset != null) DrawAssetInspector(app, body);
        else
        {
            Gui.Label(new Rect(body.x, body.y + body.height * 0.35f, body.width, 20), "No object selected", Theme.TextDim, TextAlign.Center, 12);
            Gui.Label(new Rect(body.x, body.y + body.height * 0.35f + 20, body.width, 20), "Select a GameObject in the Hierarchy or an asset in the Project", Theme.TextDisabled, TextAlign.Center, 11);
        }
    }

    static void LabelRow(ref Gui.Cursor c, string label, Action<Rect> field, float h = 18f)
    {
        var row = c.Row(h);
        Gui.Label(new Rect(row.x + 4, row.y, 104, h), label, Theme.Text, TextAlign.Left, 12);
        field(new Rect(row.x + 110, row.y, row.width - 112, h));
    }

    static string ComponentTitle(Component comp) => comp switch
    {
        MeshFilter => "Mesh Filter", MeshRenderer => "Mesh Renderer", BoxCollider => "Box Collider", SphereCollider => "Sphere Collider",
        CapsuleCollider => "Capsule Collider", MeshCollider => "Mesh Collider", _ => comp.GetType().Name
    };

    static Component FindComponentOfType(GameObject go, Type type)
    {
        for (int i = 0; i < go.Components.Count; i++) if (go.Components[i].GetType() == type) return go.Components[i];
        return null;
    }

    // ================================================================== new tag / layer dialog
    static Rect _addDialogFieldRect, _addDialogOkRect;
    static string _addDialogText = "";
    /// <summary>Rects of the "New Tag / New Layer" dialog (text field, Add button) while it is open (for automated tests).</summary>
    public static bool TryGetAddDialogRects(out Rect field, out Rect ok)
    {
        field = _addDialogFieldRect; ok = _addDialogOkRect;
        return field.width > 0 && field.height > 0;
    }

    static bool AddDialogOpen => Gui.PopupId == "add-tag" || Gui.PopupId == "add-layer";

    static void OpenAddTagPopup(EditorApp app, string kind, Rect anchor, GameObject go)
    {
        bool isTag = kind == "tag";
        string title = isTag ? "New Tag" : "New Layer";
        const float w = 228f, h = 92f;
        _addDialogText = isTag ? "" : "Layer " + app.LayerNames.Count;
        _addDialogFieldRect = default; _addDialogOkRect = default;
        Gui.BeginTextEdit("add-dialog-name", _addDialogText);
        Gui.OpenPopup("add-" + kind, anchor, w, pr =>
        {
            var bg = new Rect(pr.x, pr.y, w, h);
            D.Shadow(bg, 4f, 8f, new Color(0, 0, 0, 0.5f));
            D.Rect(bg, Color.Hex(0x383838), 4f);
            D.Border(bg, Theme.Border, 4f, 1f);
            Gui.Label(new Rect(bg.x + 10, bg.y + 6, w - 20, 18), title, Theme.TextDim, TextAlign.Left, 11);
            var fr = new Rect(bg.x + 10, bg.y + 26, w - 20, 22);
            _addDialogFieldRect = fr;
            if (Gui.IsEditing && Gui.EditingId == "add-dialog-name") _addDialogText = Gui.EditingText;
            // check Enter before TextField() consumes it (its commit ends the inline edit)
            bool enter = Gui.IsEditing && Gui.EditingId == "add-dialog-name" && In.KeyPressed(UIKey.Enter);
            string txt = _addDialogText;
            Gui.TextField(fr, ref txt, isTag ? "Tag name" : "Layer name", "add-dialog-name");
            void Commit()
            {
                string name = (_addDialogText ?? "").Trim();
                if (name.Length == 0) return;
                if (isTag)
                {
                    string added = app.AddTag(name);
                    if (added == null) return;
                    app.SetUndoLabel("Set Tag"); go.Tag = added; app.Scene.MarkChanged();
                }
                else
                {
                    int li = app.AddLayer(name);
                    if (li < 0) return;
                    app.SetUndoLabel("Set Layer"); go.Layer = li; app.Scene.MarkChanged();
                }
                Gui.CancelEdit();
                Gui.ClosePopup();
            }
            var okR = new Rect(bg.xMax - 78, bg.y + 58, 68, 22);
            _addDialogOkRect = okR;
            if (Gui.Button(okR, "Add", false, ButtonStyle.Primary, "add-dialog-ok") || enter) Commit();
            if (Gui.PopupId == "add-" + kind && Gui.Button(new Rect(bg.xMax - 152, bg.y + 58, 68, 22), "Cancel", false, ButtonStyle.Normal, "add-dialog-cancel")) { Gui.CancelEdit(); Gui.ClosePopup(); }
        }, h);
    }

    // ================================================================== Unity-style component / section headers
    /// <summary>
    /// Draws a Unity-style inspector header bar: clicking anywhere on the bar (except the enable checkbox and the remove button)
    /// folds / unfolds the section. Sections without a component (Transform) pass getEnabled/setEnabled = null.
    /// Returns the new collapsed state; <paramref name="removed"/> is true when the user clicked the X remove button.
    /// </summary>
    static bool InspectorHeader(EditorApp app, Rect head, string title, int collapseId, string badge,
        Func<bool> getEnabled, Action<bool> setEnabled, Action onRemove, out bool removed, bool dimTitle = false)
    {
        removed = false;
        bool hover = Gui.Hover(head);
        var toggleR = new Rect(head.x + 4, head.y, 18, head.height);
        var xR = new Rect(head.xMax - 22, head.y, 20, head.height);
        bool overX = onRemove != null && hover && xR.Contains(In.MousePos);
        bool overToggle = getEnabled != null && hover && toggleR.Contains(In.MousePos);
        D.Rect(head, hover && !overX ? Color.Hex(0x3C3C3C) : Color.Hex(0x333333), 3f);
        D.Rect(new Rect(head.x, head.yMax - 1, head.width, 1), Theme.Border);
        bool collapsed = app.Collapsed.Contains(collapseId);

        if (getEnabled != null)
        {
            bool en = getEnabled();
            if (Gui.Toggle(toggleR, ref en)) { app.SetUndoLabel((en ? "Enable " : "Disable ") + title); setEnabled?.Invoke(en); }
        }
        // whole-bar click target (Unity behaviour): fold / unfold from anywhere on the header, not only on the label text
        if (hover && In.LeftPressed && !overX && !overToggle)
        {
            Gui.Pressed(head);
            if (!app.Collapsed.Add(collapseId)) app.Collapsed.Remove(collapseId);
            collapsed = !collapsed;
        }
        Icons.Foldout(new Vector2(head.x + (getEnabled != null ? 31 : 14), head.center.y), !collapsed, hover ? Theme.TextBright : Theme.Text);
        float titleX = getEnabled != null ? head.x + 42 : head.x + 26;
        bool dim = dimTitle || (getEnabled != null && !getEnabled());
        Gui.LabelClipped(new Rect(titleX, head.y, head.xMax - titleX - (onRemove != null ? 52 : 8), head.height), title, dim ? Theme.TextDisabled : Theme.TextBright, TextAlign.Left, 12);
        if (!string.IsNullOrEmpty(badge))
            Gui.Label(new Rect(head.xMax - 64, head.y, 40, head.height), badge, Theme.TextDisabled, TextAlign.Right, 10);
        if (onRemove != null)
        {
            Color xc = overX ? Theme.TextBright : Theme.TextDisabled.WithAlpha(0.7f);
            if (overX) D.Rect(xR, new Color(1, 1, 1, 0.12f), 3f);
            Icons.Close(new Rect(xR.x + 3, xR.y + (xR.height - 14) * 0.5f, 14, 14), xc);
            if (overX && In.LeftPressed) { Gui.Pressed(head); removed = true; onRemove(); }
        }
        return collapsed;
    }

    /// <summary>Unity-style multi-object inspector: shows the active object's Transform (edits apply to every selected object),
    /// then the components shared by all selected objects with shared values editable at once.</summary>
    static void DrawMultiInspector(EditorApp app, Rect body)
    {
        var objs = new List<GameObject>();
        if (app.SelectedObject != null && !app.SelectedObject.IsDestroyed) objs.Add(app.SelectedObject);
        foreach (var g in app.Selection) if (g != null && !g.IsDestroyed && !objs.Contains(g)) objs.Add(g);
        if (objs.Count == 0) return;
        var primary = objs[0];

        // component types present on every selected object (first instance per object, ordered like the primary object)
        var common = new List<(Type type, List<Component> comps)>();
        foreach (var comp in primary.Components)
        {
            if (comp == null || comp is Transform) continue;
            var type = comp.GetType();
            bool dup = false;
            foreach (var it in common) if (it.type == type) { dup = true; break; }
            if (dup) continue;
            var list = new List<Component> { comp };
            bool all = true;
            for (int i = 1; i < objs.Count; i++)
            {
                var fc = FindComponentOfType(objs[i], type);
                if (fc == null) { all = false; break; }
                list.Add(fc);
            }
            if (all) common.Add((type, list));
        }

        float est = 196; foreach (var kv in common) est += CompHeight(kv.comps[0]) + 26;
        var contentR = new Rect(body.x + 6, body.y + 4, body.width - 12, body.height - 8);
        float scroll = Gui.BeginScroll("inspector", contentR, est);
        var c = new Gui.Cursor(new Rect(contentR.x, contentR.y - scroll, contentR.width - (est > contentR.height ? 10 : 0), contentR.height), 2f);

        // ---- header: "N Objects selected" + quick actions + names preview
        var head = c.Row(24);
        Icons.EmptyGlyph(new Rect(head.x + 1, head.y + 3, 17, 17), Color.Hex(0x93A9C6), true);
        Gui.LabelClipped(new Rect(head.x + 23, head.y, head.width - 176, head.height), $"{objs.Count} Objects selected", Theme.TextBright, TextAlign.Left, 13);
        if (Gui.Button(new Rect(head.xMax - 144, head.y + 1, 68, 21), "Duplicate")) app.DuplicateSelected();
        if (Gui.Button(new Rect(head.xMax - 72, head.y + 1, 70, 21), "Delete")) app.DeleteSelected();
        var namesRow = c.Row(18);
        string names = string.Join(", ", objs.Take(3).Select(o => o.Name));
        if (objs.Count > 3) names += $", +{objs.Count - 3} more";
        Gui.LabelClipped(new Rect(namesRow.x + 23, namesRow.y, namesRow.width - 23, namesRow.height), names, Theme.TextDim, TextAlign.Left, 11);
        c.Space(2);
        D.Rect(new Rect(c.Area.x, c.Y - 2, c.Area.width, 1), Theme.Border);
        c.Space(2);

        // ---- Transform: values of the active object; edits apply the world delta / rotation / scale ratio to every selected object
        var pt = primary.Transform;
        {
            var trHead = c.Row(24);
            _inspectorHeaderRects["multi:transform"] = trHead;
            bool trCollapsed = InspectorHeader(app, trHead, "Transform", MultiTransformKey, null, null, null, null, out _);
            if (!trCollapsed)
            {
                LabelRow(ref c, "Position", fr =>
                {
                    Vector3 before = pt.Position; var v = before;
                    if (Gui.Vec3Field(fr, ref v, 0.02f, "multi-pos"))
                    {
                        Vector3 delta = v - before;
                        app.SetUndoLabel($"Move {objs.Count} objects");
                        foreach (var o in objs) { var t = o.Transform; if (t == pt) t.Position = v; else t.Position += delta; }
                    }
                });
                LabelRow(ref c, "Rotation", fr =>
                {
                    var v = pt.EulerAngles;
                    if (Gui.Vec3Field(fr, ref v, 0.5f, "multi-rot"))
                    {
                        Quaternion qb = pt.Rotation, qa = Quaternion.Euler(v);
                        Quaternion dq = qa * qb.Inverse();
                        app.SetUndoLabel($"Rotate {objs.Count} objects");
                        foreach (var o in objs) { var t = o.Transform; if (t == pt) t.Rotation = qa; else t.Rotation = dq * t.Rotation; }
                    }
                });
                LabelRow(ref c, "Scale", fr =>
                {
                    Vector3 before = pt.LocalScale; var v = before;
                    if (Gui.Vec3Field(fr, ref v, 0.01f, "multi-scl"))
                    {
                        Vector3 f = new(MathF.Abs(before.x) > 1e-6f ? v.x / before.x : 1f, MathF.Abs(before.y) > 1e-6f ? v.y / before.y : 1f, MathF.Abs(before.z) > 1e-6f ? v.z / before.z : 1f);
                        app.SetUndoLabel($"Scale {objs.Count} objects");
                        foreach (var o in objs) { var t = o.Transform; if (t == pt) t.LocalScale = v; else t.LocalScale = Vector3.Scale(t.LocalScale, f); }
                    }
                });
            }
            c.Space(2);
        }

        // ---- common components (present on every selected object) edited as shared values
        foreach (var (_, comps) in common) DrawMultiComponent(app, ref c, comps);

        if (common.Count == 0)
        {
            c.Space(6);
            var hint = c.Row(18);
            Gui.Label(new Rect(c.Area.x + 4, hint.y, c.Area.width - 8, 18), "No components are shared by all selected objects.", Theme.TextDim, TextAlign.Left, 11);
        }
        Gui.EndScroll("inspector", contentR);
    }

    /// <summary>Multi-object editing of one component type: every field writes the same value to all selected objects' components.</summary>
    static void DrawMultiComponent(EditorApp app, ref Gui.Cursor c, List<Component> comps)
    {
        var cur = c; // local copy: field helpers (lambdas / local functions) cannot capture a ref parameter
        var first = comps[0];
        string title = ComponentTitle(first);
        int id = ("multi:" + first.GetType().Name).GetHashCode();
        var head = cur.Row(24);
        _inspectorHeaderRects["multi:comp:" + title] = head;
        bool collapsed = InspectorHeader(app, head, title, id, $"x{comps.Count}",
            () => first.Enabled,
            v => { app.SetUndoLabel((v ? "Enable " : "Disable ") + title); foreach (var cm in comps) { cm.Enabled = v; } },
            () => { app.SetUndoLabel("Remove " + title); foreach (var cm in comps.ToArray()) cm.GameObject.RemoveComponent(cm); },
            out bool removed);
        if (removed) { c = cur; return; }
        if (collapsed) { cur.Space(2); c = cur; return; }

        // ---- shared field helpers
        void FloatRow(string label, string fid, Func<float> get, Action<float> set, float speed = 0.02f, string fmt = "0.##", Func<float, float> clamp = null)
        {
            LabelRow(ref cur, label, fr =>
            {
                float v = get();
                if (Gui.FloatField(fr, ref v, speed, fmt, fid)) { if (clamp != null) v = clamp(v); set(v); }
            });
        }
        void BoolRow(string label, Func<bool> get, Action<bool> set)
        {
            var r = cur.Row(18);
            Gui.Label(new Rect(r.x + 4, r.y, 104, 18), label, Theme.Text);
            ToggleProp(new Rect(r.x + 110, r.y, 18, 18), get, set);
        }
        void Vec3Row(string label, string fid, float speed, Func<Vector3> get, Action<Vector3> set)
        {
            LabelRow(ref cur, label, fr => { var v = get(); if (Gui.Vec3Field(fr, ref v, speed, fid)) set(v); });
        }
        void ColorRow(string label, string fid, Func<Color> get, Action<Color> set, bool alpha)
        {
            LabelRow(ref cur, label, fr => { var col = get(); if (Gui.ColorField(fr, ref col, alpha, fid)) set(col); });
        }
        void AssetRow(string label, string fieldId, string display, string currentGuid, int iconKind, AssetKind dropKind, string title, string noneLabel, Action<AssetEntry> onPick, Action onPing)
        {
            LabelRow(ref cur, label, fr =>
            {
                AssetRefField(app, fr, display, iconKind, fieldId, currentGuid, new[] { dropKind }, title, noneLabel, onPick, onPing);
                if (app.TryDrop(fr, out var da) && da.Kind == dropKind) onPick(da);
            });
        }

        switch (first)
        {
            case Camera _:
                {
                    var cams = comps.Select(x => (Camera)x).ToList();
                    FloatRow("Field of View", id + "/fov", () => cams[0].FieldOfView, v => cams.ForEach(x => x.FieldOfView = v), 0.1f, "0.##", v => Mathf.Clamp(v, 5f, 150f));
                    LabelRow(ref cur, "Near / Far", fr =>
                    {
                        float hw = (fr.width - 3) / 2f; float n = cams[0].NearClipPlane, f = cams[0].FarClipPlane;
                        if (Gui.FloatField(new Rect(fr.x, fr.y, hw, fr.height), ref n, 0.005f, "0.##", id + "/near")) { n = MathF.Max(0.01f, n); cams.ForEach(x => x.NearClipPlane = n); }
                        if (Gui.FloatField(new Rect(fr.x + hw + 3, fr.y, hw, fr.height), ref f, 0.5f, "0.#", id + "/far")) { f = MathF.Max(cams[0].NearClipPlane + 0.1f, f); cams.ForEach(x => x.FarClipPlane = f); }
                    });
                    ColorRow("Background", id + "/bg", () => cams[0].Background, col => cams.ForEach(x => x.Background = col), true);
                    FloatRow("Exposure", id + "/exp", () => cams[0].Exposure, v => cams.ForEach(x => x.Exposure = v), 0.01f, "0.##", v => Mathf.Clamp(v, 0.1f, 5f));
                    FloatRow("Depth", id + "/depth", () => cams[0].Depth, v => cams.ForEach(x => x.Depth = (int)v), 0.05f, "0");
                    BoolRow("Clear Skybox", () => cams[0].ClearSkybox, v => cams.ForEach(x => x.ClearSkybox = v));
                    break;
                }
            case Light _:
                {
                    var lights = comps.Select(x => (Light)x).ToList();
                    LabelRow(ref cur, "Type", fr =>
                    {
                        int ti = Gui.Dropdown(fr, EditorApp.LightTypeNames, (int)lights[0].Type, 0, id + "/type");
                        if (ti != (int)lights[0].Type) { var nt = (LightType)Mathf.Clamp(ti, 0, 2); lights.ForEach(x => x.Type = nt); }
                    });
                    ColorRow("Color", id + "/color", () => lights[0].Color, col => lights.ForEach(x => x.Color = col), false);
                    FloatRow("Intensity", id + "/int", () => lights[0].Intensity, v => lights.ForEach(x => x.Intensity = v), 0.02f, "0.##", v => MathF.Max(0, v));
                    if (lights[0].Type != LightType.Directional)
                        FloatRow("Range", id + "/range", () => lights[0].Range, v => lights.ForEach(x => x.Range = v), 0.05f, "0.##", v => MathF.Max(0.1f, v));
                    if (lights[0].Type == LightType.Spot)
                    {
                        FloatRow("Spot Angle", id + "/spot", () => lights[0].SpotAngle, v => lights.ForEach(x => x.SpotAngle = v), 0.2f, "0.#", v => Mathf.Clamp(v, 1f, 179f));
                        FloatRow("Inner Angle", id + "/inner", () => lights[0].InnerSpotAngle, v => lights.ForEach(x => x.InnerSpotAngle = Mathf.Clamp(v, 0f, x.SpotAngle)), 0.2f, "0.#");
                    }
                    BoolRow("Cast Shadows", () => lights[0].CastShadows, v => lights.ForEach(x => x.CastShadows = v));
                    if (lights[0].CastShadows && lights[0].Type == LightType.Directional)
                        FloatRow("Shadow Strength", id + "/ss", () => lights[0].ShadowStrength, v => lights.ForEach(x => x.ShadowStrength = v), 0.01f, "0.##", Mathf.Clamp01);
                    break;
                }
            case MeshFilter _:
                {
                    var mfs = comps.Select(x => (MeshFilter)x).ToList();
                    AssetRow("Mesh", "multi-mesh", AssetDatabase.GetEntry(mfs[0].MeshGuid)?.Name ?? "None (Mesh)", mfs[0].MeshGuid, 0, AssetKind.Model, "Select Mesh", "None (Mesh)",
                        e => { app.SetUndoLabel("Assign Mesh"); mfs.ForEach(x => x.MeshGuid = e?.Guid ?? ""); }, () => app.PingAsset(mfs[0].MeshGuid));
                    break;
                }
            case MeshRenderer _:
                {
                    var mrs = comps.Select(x => (MeshRenderer)x).ToList();
                    AssetRow("Material", "multi-material", AssetDatabase.GetEntry(mrs[0].MaterialGuid)?.Name ?? "None (Material)", mrs[0].MaterialGuid, 1, AssetKind.Material, "Select Material", "None (Material)",
                        e => { app.SetUndoLabel("Assign Material"); mrs.ForEach(x => x.MaterialGuid = e?.Guid ?? ""); }, () => app.PingAsset(mrs[0].MaterialGuid));
                    ColorRow("Tint", id + "/tint", () => mrs[0].Tint, col => mrs.ForEach(x => x.Tint = col), true);
                    {
                        var r1 = cur.Row(18);
                        Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Cast Shadows", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => mrs[0].CastShadows, v => mrs.ForEach(x => x.CastShadows = v));
                        Gui.Label(new Rect(r1.x + 140, r1.y, 80, 18), "Receive", Theme.Text); ToggleProp(new Rect(r1.x + 190, r1.y, 18, 18), () => mrs[0].ReceiveShadows, v => mrs.ForEach(x => x.ReceiveShadows = v));
                    }
                    break;
                }
            case Animator _:
                {
                    var ans = comps.Select(x => (Animator)x).ToList();
                    AssetRow("Controller", "multi-controller", AssetDatabase.GetEntry(ans[0].ControllerGuid)?.Name ?? "None (Animator Controller)", ans[0].ControllerGuid, 2, AssetKind.Controller, "Select Animator Controller", "None (Animator Controller)",
                        e => { app.SetUndoLabel("Assign Controller"); ans.ForEach(x => x.ControllerGuid = e?.Guid ?? ""); }, () => app.PingAsset(ans[0].ControllerGuid));
                    AssetRow("Clip", "multi-clip", AssetDatabase.GetEntry(ans[0].ClipGuid)?.Name ?? "None (Animation Clip)", ans[0].ClipGuid, 2, AssetKind.Animation, "Select Animation Clip", "None (Animation Clip)",
                        e => { app.SetUndoLabel("Assign Animation"); ans.ForEach(x => x.ClipGuid = e?.Guid ?? ""); }, () => app.PingAsset(ans[0].ClipGuid));
                    FloatRow("Speed", id + "/speed", () => ans[0].Speed, v => ans.ForEach(x => x.Speed = v), 0.01f, "0.##");
                    {
                        var r1 = cur.Row(18);
                        Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Loop", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => ans[0].Loop, v => ans.ForEach(x => x.Loop = v));
                        Gui.Label(new Rect(r1.x + 136, r1.y, 96, 18), "Play On Awake", Theme.Text); ToggleProp(new Rect(r1.x + 228, r1.y, 18, 18), () => ans[0].PlayOnAwake, v => ans.ForEach(x => x.PlayOnAwake = v));
                    }
                    {
                        var r2 = cur.Row(18);
                        Gui.Label(new Rect(r2.x + 4, r2.y, 104, 18), "Apply Root Motion", Theme.Text); ToggleProp(new Rect(r2.x + 110, r2.y, 18, 18), () => ans[0].ApplyRootMotion, v => ans.ForEach(x => x.ApplyRootMotion = v));
                    }
                    break;
                }
            case Rigidbody _:
                {
                    var rbs = comps.Select(x => (Rigidbody)x).ToList();
                    FloatRow("Mass", id + "/mass", () => rbs[0].Mass, v => rbs.ForEach(x => x.Mass = v), 0.02f, "0.##", v => MathF.Max(0.01f, v));
                    FloatRow("Drag", id + "/drag", () => rbs[0].Drag, v => rbs.ForEach(x => x.Drag = v), 0.01f, "0.##", v => MathF.Max(0, v));
                    FloatRow("Angular Drag", id + "/adrag", () => rbs[0].AngularDrag, v => rbs.ForEach(x => x.AngularDrag = v), 0.01f, "0.##", v => MathF.Max(0, v));
                    BoolRow("Use Gravity", () => rbs[0].UseGravity, v => rbs.ForEach(x => x.UseGravity = v));
                    {
                        var r1 = cur.Row(18);
                        Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Is Kinematic", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => rbs[0].IsKinematic, v => rbs.ForEach(x => x.IsKinematic = v));
                        Gui.Label(new Rect(r1.x + 140, r1.y, 90, 18), "Freeze Rot.", Theme.Text); ToggleProp(new Rect(r1.x + 212, r1.y, 18, 18), () => rbs[0].FreezeRotation, v => rbs.ForEach(x => x.FreezeRotation = v));
                    }
                    break;
                }
            case BoxCollider _:
                {
                    var cs = comps.Select(x => (BoxCollider)x).ToList();
                    Vec3Row("Size", id + "/size", 0.01f, () => cs[0].Size, v => cs.ForEach(x => x.Size = v));
                    Vec3Row("Center", id + "/ctr", 0.01f, () => cs[0].Center, v => cs.ForEach(x => x.Center = v));
                    BoolRow("Is Trigger", () => cs[0].IsTrigger, v => cs.ForEach(x => x.IsTrigger = v));
                    break;
                }
            case SphereCollider _:
                {
                    var cs = comps.Select(x => (SphereCollider)x).ToList();
                    FloatRow("Radius", id + "/r", () => cs[0].Radius, v => cs.ForEach(x => x.Radius = v), 0.01f, "0.###", v => MathF.Max(0.001f, v));
                    Vec3Row("Center", id + "/ctr", 0.01f, () => cs[0].Center, v => cs.ForEach(x => x.Center = v));
                    BoolRow("Is Trigger", () => cs[0].IsTrigger, v => cs.ForEach(x => x.IsTrigger = v));
                    break;
                }
            case CapsuleCollider _:
                {
                    var cs = comps.Select(x => (CapsuleCollider)x).ToList();
                    FloatRow("Radius", id + "/r", () => cs[0].Radius, v => cs.ForEach(x => x.Radius = v), 0.01f, "0.###", v => MathF.Max(0.001f, v));
                    FloatRow("Height", id + "/h", () => cs[0].Height, v => cs.ForEach(x => x.Height = v), 0.01f, "0.###", v => MathF.Max(0.001f, v));
                    Vec3Row("Center", id + "/ctr", 0.01f, () => cs[0].Center, v => cs.ForEach(x => x.Center = v));
                    BoolRow("Is Trigger", () => cs[0].IsTrigger, v => cs.ForEach(x => x.IsTrigger = v));
                    break;
                }
            case MeshCollider _:
                {
                    var cs = comps.Select(x => (MeshCollider)x).ToList();
                    BoolRow("Convex", () => cs[0].Convex, v => cs.ForEach(x => x.Convex = v));
                    break;
                }
            default:
                {
                    var r = cur.Row(18);
                    Gui.Label(new Rect(r.x + 4, r.y, r.width - 8, 18), "Multi-object editing is not supported for this component type.", Theme.TextDim, TextAlign.Left, 11);
                    break;
                }
        }
        cur.Space(2);
        c = cur; // hand the advanced cursor back to the inspector layout
    }

    static void DrawObjectInspector(EditorApp app, Rect body)
    {
        var go = app.SelectedObject;
        var t = go.Transform;
        int transformKey = t.InstanceId;
        float est = 140;
        if (!app.Collapsed.Contains(transformKey)) est += 3 * 20;
        foreach (var comp in go.Components)
        {
            if (comp is Transform) continue;
            est += 26 + (app.Collapsed.Contains(comp.InstanceId) ? 0 : CompHeight(comp));
        }
        est += 40;
        var contentR = new Rect(body.x + 6, body.y + 4, body.width - 12, body.height - 8);
        float scroll = Gui.BeginScroll("inspector", contentR, est);
        var c = new Gui.Cursor(new Rect(contentR.x, contentR.y - scroll, contentR.width - (est > contentR.height ? 10 : 0), contentR.height), 2f);

        // ---- header: active + name
        var head = c.Row(22);
        bool active = go.ActiveSelf;
        if (Gui.Toggle(new Rect(head.x, head.y, 20, 22), ref active)) { app.SetUndoLabel((active ? "Activate " : "Deactivate ") + go.Name); go.ActiveSelf = active; app.Scene.MarkChanged(); }
        string name = go.Name;
        if (Gui.TextField(new Rect(head.x + 24, head.y + 1, head.width - 24, 20), ref name, "Name", "go-name")) { if (!string.IsNullOrWhiteSpace(name)) { app.SetUndoLabel("Rename " + go.Name); go.SetName(name); app.Scene.MarkChanged(); } }
        // ---- tag / layer (Unity-style: editable here, with "Add Tag..." / "Add Layer..." entries to manage the lists)
        var row2 = c.Row(20);
        float halfW = (row2.width - 6) / 2f;
        Gui.Label(new Rect(row2.x + 4, row2.y, 30, 20), "Tag", Theme.TextDim, TextAlign.Left, 11);
        var tagOpts = new string[app.Tags.Count + 1];
        app.Tags.CopyTo(tagOpts, 0); tagOpts[app.Tags.Count] = "Add Tag...";
        var tagField = new Rect(row2.x + 32, row2.y, halfW - 32, 20);
        int tagIdx = Gui.Dropdown(tagField, tagOpts, Mathf.Clamp(app.IndexOfTag(go.Tag), 0, app.Tags.Count - 1), halfW, "go-tag");
        if (tagIdx == app.Tags.Count) OpenAddTagPopup(app, "tag", tagField, go);
        else if (tagIdx >= 0 && tagIdx < app.Tags.Count && app.Tags[tagIdx] != go.Tag) { app.SetUndoLabel("Set Tag"); go.Tag = app.Tags[tagIdx]; app.Scene.MarkChanged(); }
        Gui.Label(new Rect(row2.x + halfW + 8, row2.y, 38, 20), "Layer", Theme.TextDim, TextAlign.Left, 11);
        var layerOpts = new string[app.LayerNames.Count + 1];
        app.LayerNames.CopyTo(layerOpts, 0); layerOpts[app.LayerNames.Count] = "Add Layer...";
        var layerField = new Rect(row2.x + halfW + 42, row2.y, halfW - 42, 20);
        int layerIdx = Gui.Dropdown(layerField, layerOpts, Mathf.Clamp(go.Layer, 0, app.LayerNames.Count - 1), halfW, "go-layer");
        if (layerIdx == app.LayerNames.Count) OpenAddTagPopup(app, "layer", layerField, go);
        else if (layerIdx >= 0 && layerIdx < app.LayerNames.Count && layerIdx != go.Layer) { app.SetUndoLabel("Set Layer"); go.Layer = layerIdx; app.Scene.MarkChanged(); }
        c.Space(4);

        // ---- Transform (foldable like every other component)
        {
            var trHead = c.Row(24);
            _inspectorHeaderRects["transform"] = trHead;
            bool collapsed = InspectorHeader(app, trHead, "Transform", transformKey, null, null, null, null, out _);
            if (!collapsed)
            {
                LabelRow(ref c, "Position", fr => { var v = t.LocalPosition; if (Gui.Vec3Field(fr, ref v, 0.02f, "pos")) t.LocalPosition = v; });
                LabelRow(ref c, "Rotation", fr => { var v = t.LocalEulerAngles; if (Gui.Vec3Field(fr, ref v, 0.5f, "rot")) t.LocalEulerAngles = v; });
                LabelRow(ref c, "Scale", fr => { var v = t.LocalScale; if (Gui.Vec3Field(fr, ref v, 0.01f, "scl")) t.LocalScale = v; });
            }
            c.Space(2);
        }

        // ---- components
        foreach (var comp in go.Components.ToArray())
        {
            if (comp is Transform) continue;
            DrawComponent(app, ref c, comp, comp.InstanceId);
        }

        // ---- add component
        c.Space(4);
        var addRow = c.Row(24);
        bool addHover = Gui.Hover(addRow);
        D.Rect(addRow, addHover ? Color.Hex(0x4F4F4F) : Color.Hex(0x444444), 3f);
        D.Border(addRow, Theme.Border, 3f);
        Gui.Label(addRow, "Add Component", Theme.Text, TextAlign.Center);
        if (addHover && In.LeftPressed)
        {
            Gui.Pressed(addRow);
            var anchor = new Rect(addRow.x, addRow.y + 24, 1, 0);
            Gui.OpenPopup("add-comp", anchor, 180, pr =>
            {
                var items = AddComponentNames.Select(n => (n, (Action)(() => app.AddComponentByTypeName(n)))).ToArray();
                DrawSimplePopup(pr, items);
            }, AddComponentNames.Length * 23 + 8);
        }
        Gui.EndScroll("inspector", contentR);
    }

    static float CompHeight(Component comp) => comp switch
    {
        Camera => 6 * 20, Light => 7 * 20, MeshFilter => 22, MeshRenderer => 3 * 20, SkinnedMeshRenderer smr => (5 + MorphRowCount(smr)) * 20, Animator => 7 * 20,
        TwoBoneIKConstraint => 11 * 20, LookAtIKConstraint => 11 * 20, FootGrounderConstraint => 14 * 20,
        MultiBoneIKConstraint => 8 * 20, SpringBoneConstraint => 8 * 20, RagdollConstraint => 11 * 20,
        Rigidbody => 6 * 20, BoxCollider => 3 * 20, SphereCollider => 3 * 20, CapsuleCollider => 4 * 20, MeshCollider => 2 * 20,
        _ => 20
    };

    static int MorphRowCount(SkinnedMeshRenderer smr)
    {
        var model = AssetDatabase.LoadModel(smr?.ModelGuid);
        return model?.Mesh?.MorphTargets != null ? Math.Min(8, model.Mesh.MorphTargets.Count) : 0;
    }

    static void DrawComponent(EditorApp app, ref Gui.Cursor c, Component comp, int id)
    {
        string title = comp switch
        {
            MeshFilter => "Mesh Filter", MeshRenderer => "Mesh Renderer", SkinnedMeshRenderer => "Skinned Mesh Renderer", BoxCollider => "Box Collider", SphereCollider => "Sphere Collider",
            CapsuleCollider => "Capsule Collider", MeshCollider => "Mesh Collider", _ => comp.GetType().Name
        };
        var head = c.Row(24);
        _inspectorHeaderRects["comp:" + title] = head;
        // Unity behaviour: the entire header bar folds / unfolds; the checkbox toggles the component, the X removes it
        bool collapsed = InspectorHeader(app, head, title, id, null, () => comp.Enabled, v => comp.Enabled = v, () => comp.GameObject.RemoveComponent(comp), out bool removed);
        if (removed) return;
        if (collapsed) { c.Space(2); return; }

        switch (comp)
        {
            case Camera cam:
                LabelRow(ref c, "Field of View", fr => { float v = cam.FieldOfView; if (Gui.FloatField(fr, ref v, 0.1f, "0.##", id + "/fov")) cam.FieldOfView = Mathf.Clamp(v, 5f, 150f); });
                LabelRow(ref c, "Near / Far", fr =>
                {
                    float hw = (fr.width - 3) / 2f; float n = cam.NearClipPlane, f = cam.FarClipPlane;
                    if (Gui.FloatField(new Rect(fr.x, fr.y, hw, fr.height), ref n, 0.005f, "0.##", id + "/near")) cam.NearClipPlane = MathF.Max(0.01f, n);
                    if (Gui.FloatField(new Rect(fr.x + hw + 3, fr.y, hw, fr.height), ref f, 0.5f, "0.#", id + "/far")) cam.FarClipPlane = MathF.Max(cam.NearClipPlane + 0.1f, f);
                });
                LabelRow(ref c, "Background", fr => { var col = cam.Background; if (Gui.ColorField(fr, ref col, true, id + "/bg")) cam.Background = col; });
                LabelRow(ref c, "Exposure", fr => { float v = cam.Exposure; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/exp")) cam.Exposure = Mathf.Clamp(v, 0.1f, 5f); });
                LabelRow(ref c, "Depth", fr => { float v = cam.Depth; if (Gui.FloatField(fr, ref v, 0.05f, "0", id + "/depth")) cam.Depth = (int)v; });
                var rrow = c.Row(18); Gui.Label(new Rect(rrow.x + 4, rrow.y, 104, 18), "Clear Skybox", Theme.Text); ToggleProp(new Rect(rrow.x + 110, rrow.y, 18, 18), () => cam.ClearSkybox, v => cam.ClearSkybox = v);
                break;
            case Light l:
                LabelRow(ref c, "Type", fr =>
                {
                    int ti = Gui.Dropdown(fr, EditorApp.LightTypeNames, (int)l.Type, 0, id + "/type");
                    l.Type = (LightType)Mathf.Clamp(ti, 0, 2);
                });
                LabelRow(ref c, "Color", fr => { var col = l.Color; if (Gui.ColorField(fr, ref col, false, id + "/color")) l.Color = col; });
                LabelRow(ref c, "Intensity", fr => { float v = l.Intensity; if (Gui.FloatField(fr, ref v, 0.02f, "0.##", id + "/int")) l.Intensity = MathF.Max(0, v); });
                if (l.Type != LightType.Directional)
                    LabelRow(ref c, "Range", fr => { float v = l.Range; if (Gui.FloatField(fr, ref v, 0.05f, "0.##", id + "/range")) l.Range = MathF.Max(0.1f, v); });
                if (l.Type == LightType.Spot)
                {
                    LabelRow(ref c, "Spot Angle", fr => { float v = l.SpotAngle; if (Gui.FloatField(fr, ref v, 0.2f, "0.#", id + "/spot")) l.SpotAngle = Mathf.Clamp(v, 1f, 179f); });
                    LabelRow(ref c, "Inner Angle", fr => { float v = l.InnerSpotAngle; if (Gui.FloatField(fr, ref v, 0.2f, "0.#", id + "/inner")) l.InnerSpotAngle = Mathf.Clamp(v, 0f, l.SpotAngle); });
                }
                var srow = c.Row(18);
                Gui.Label(new Rect(srow.x + 4, srow.y, 104, 18), "Cast Shadows", Theme.Text);
                ToggleProp(new Rect(srow.x + 110, srow.y, 18, 18), () => l.CastShadows, v => l.CastShadows = v);
                if (l.CastShadows && l.Type == LightType.Directional)
                    LabelRow(ref c, "Shadow Strength", fr => { float v = l.ShadowStrength; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/ss")) l.ShadowStrength = Mathf.Clamp01(v); });
                break;
            case MeshFilter mf:
                LabelRow(ref c, "Mesh", fr =>
                {
                    AssetRefField(app, fr, AssetDatabase.GetEntry(mf.MeshGuid)?.Name ?? "None (Mesh)", 0, "mesh", mf.MeshGuid, new[] { AssetKind.Model }, "Select Mesh", "None (Mesh)",
                        e => { app.SetUndoLabel("Assign Mesh"); mf.MeshGuid = e?.Guid ?? ""; }, () => app.PingAsset(mf.MeshGuid));
                    if (app.TryDrop(fr, out var da) && da.Kind == AssetKind.Model) { app.SetUndoLabel("Assign Mesh"); mf.MeshGuid = da.Guid; }
                });
                break;
            case MeshRenderer mr:
                LabelRow(ref c, "Material", fr =>
                {
                    AssetRefField(app, fr, AssetDatabase.GetEntry(mr.MaterialGuid)?.Name ?? "None (Material)", 1, "material", mr.MaterialGuid, new[] { AssetKind.Material }, "Select Material", "None (Material)",
                        e => { app.SetUndoLabel("Assign Material"); mr.MaterialGuid = e?.Guid ?? ""; }, () => app.PingAsset(mr.MaterialGuid));
                    if (app.TryDrop(fr, out var da) && da.Kind == AssetKind.Material) { app.SetUndoLabel("Assign Material"); mr.MaterialGuid = da.Guid; }
                });
                LabelRow(ref c, "Tint", fr => { var col = mr.Tint; if (Gui.ColorField(fr, ref col, true, id + "/tint")) mr.Tint = col; });
                {
                    var r1 = c.Row(18);
                    Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Cast Shadows", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => mr.CastShadows, v => mr.CastShadows = v);
                    Gui.Label(new Rect(r1.x + 140, r1.y, 80, 18), "Receive", Theme.Text); ToggleProp(new Rect(r1.x + 190, r1.y, 18, 18), () => mr.ReceiveShadows, v => mr.ReceiveShadows = v);
                }
                break;
            case SkinnedMeshRenderer smr:
                {
                    var model = AssetDatabase.LoadModel(smr.ModelGuid);
                    LabelRow(ref c, "Model", fr =>
                    {
                        ObjectField(app, fr, model?.Name ?? "None (glTF Model)", 0, () => app.PingAsset(smr.ModelGuid), id + "/model");
                        if (app.TryDrop(fr, out var da) && da.Kind == AssetKind.Model && AssetDatabase.LoadModel(da.Guid) != null)
                        { app.SetUndoLabel("Assign Model"); smr.ModelGuid = da.Guid; }
                    });
                    LabelRow(ref c, "Skeleton", fr => Gui.LabelClipped(new Rect(fr.x + 4, fr.y, fr.width - 8, fr.height),
                        model != null ? $"{model.Bones.Count} bones · {model.PaletteCount} joint slots · {model.Mesh.SubMeshes.Count} sub-meshes" : "None (glTF model)", Theme.TextDim, TextAlign.Left, 11));
                    {
                        var model2 = AssetDatabase.LoadModel(smr.ModelGuid);
                        int slots = model2 != null ? Math.Max(1, model2.Mesh.SubMeshes.Count) : 0;
                        LabelRow(ref c, "Materials", fr => Gui.LabelClipped(new Rect(fr.x + 4, fr.y, fr.width - 8, fr.height),
                            slots > 0 ? $"{slots} sub-mesh material slot(s) · embedded in the model" : "No model assigned", Theme.TextDim, TextAlign.Left, 10));
                    }
                    LabelRow(ref c, "Tint", fr => { var col = smr.Tint; if (Gui.ColorField(fr, ref col, true, id + "/tint")) smr.Tint = col; });
                    {
                        var r1 = c.Row(18);
                        Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Cast Shadows", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => smr.CastShadows, v => smr.CastShadows = v);
                        Gui.Label(new Rect(r1.x + 140, r1.y, 80, 18), "Receive", Theme.Text); ToggleProp(new Rect(r1.x + 190, r1.y, 18, 18), () => smr.ReceiveShadows, v => smr.ReceiveShadows = v);
                    }
                    if (model != null && model.Mesh != null && model.Mesh.MorphTargets.Count > 0)
                    {
                        var morphs = model.Mesh.MorphTargets;
                        int mc = Math.Min(8, morphs.Count);
                        var mw = smr.MorphWeights;
                        if (mw == null || mw.Length != morphs.Count)
                        {
                            var nw = new float[morphs.Count];
                            if (mw != null) Array.Copy(mw, nw, Math.Min(mw.Length, nw.Length));
                            smr.MorphWeights = nw; mw = nw;
                        }
                        for (int mi = 0; mi < mc; mi++)
                        {
                            int idxM = mi;
                            LabelRow(ref c, "Morph " + morphs[idxM].Name, fr =>
                            {
                                float v = idxM < mw.Length ? mw[idxM] : 0f;
                                if (Gui.FloatField(fr, ref v, 0.005f, "0.##", id + "/morph/" + idxM))
                                {
                                    var arr = smr.MorphWeights;
                                    if (arr != null && idxM < arr.Length) arr[idxM] = Mathf.Clamp(v, -1f, 2f);
                                }
                            });
                        }
                    }
                    break;
                }
            case Animator an:
                LabelRow(ref c, "Controller", fr =>
                {
                    string nm = AssetDatabase.GetEntry(an.ControllerGuid)?.Name ?? "None (Animator Controller)";
                    AssetRefField(app, fr, nm, 2, "controller", an.ControllerGuid, new[] { AssetKind.Controller }, "Select Animator Controller", "None (Animator Controller)",
                        e => { app.SetUndoLabel("Assign Controller"); an.ControllerGuid = e?.Guid ?? ""; }, () => app.PingAsset(an.ControllerGuid));
                    if (app.TryDrop(fr, out var da) && da.Kind == AssetKind.Controller) { app.SetUndoLabel("Assign Controller"); an.ControllerGuid = da.Guid; }
                });
                LabelRow(ref c, "Clip (Legacy)", fr =>
                {
                    string nm = AssetDatabase.GetEntry(an.ClipGuid)?.Name ?? "None (Animation Clip)";
                    AssetRefField(app, fr, nm, 2, "clip", an.ClipGuid, new[] { AssetKind.Animation }, "Select Animation Clip", "None (Animation Clip)",
                        e => { app.SetUndoLabel("Assign Animation"); an.ClipGuid = e?.Guid ?? ""; }, () => app.PingAsset(an.ClipGuid));
                    if (app.TryDrop(fr, out var da) && da.Kind == AssetKind.Animation) { app.SetUndoLabel("Assign Animation"); an.ClipGuid = da.Guid; }
                });
                LabelRow(ref c, "Speed", fr => { float v = an.Speed; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/speed")) an.Speed = v; });
                {
                    var r1 = c.Row(18);
                    Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Loop", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => an.Loop, v => an.Loop = v);
                    Gui.Label(new Rect(r1.x + 136, r1.y, 96, 18), "Play On Awake", Theme.Text); ToggleProp(new Rect(r1.x + 228, r1.y, 18, 18), () => an.PlayOnAwake, v => an.PlayOnAwake = v);
                }
                LabelRow(ref c, "Root Motion", fr =>
                {
                    ToggleProp(new Rect(fr.x, fr.y, 18, 18), () => an.ApplyRootMotion, v => { app.SetUndoLabel("Toggle Root Motion"); an.ApplyRootMotion = v; });
                    Gui.Label(new Rect(fr.x + 24, fr.y, fr.width - 24, 18), "Apply Root Motion (extract skeleton root joint delta)", Theme.TextDim, TextAlign.Left, 10);
                });
                {
                    var r1 = c.Row(20);
                    if (!string.IsNullOrEmpty(an.ControllerGuid) && Gui.Button(new Rect(r1.x + 4, r1.y, 112, 18), "Edit Animator", false, ButtonStyle.Normal, id + "/edit-animator"))
                    {
                        var ce = AssetDatabase.GetEntry(an.ControllerGuid);
                        if (ce != null) app.OpenAnimatorController(ce, an.GameObject);
                    }
                    if (Gui.Button(new Rect(r1.x + 122, r1.y, 112, 18), "Edit Animation", false, ButtonStyle.Normal, id + "/edit-animation")) app.OpenAnimationPanelFor(an.GameObject);
                }
                break;
            case TwoBoneIKConstraint ik:
                LabelRow(ref c, "Root Joint", fr => { string s = ik.RootJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path", id + "/root")) ik.RootJoint = s; });
                LabelRow(ref c, "Mid Joint", fr => { string s = ik.MidJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path", id + "/mid")) ik.MidJoint = s; });
                LabelRow(ref c, "Tip Joint", fr => { string s = ik.TipJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path", id + "/tip")) ik.TipJoint = s; });
                LabelRow(ref c, "Target Path", fr => { string s = ik.TargetPath; if (Gui.TextField(fr, ref s, "Scene Transform path (optional)", id + "/tpath")) ik.TargetPath = s; });
                LabelRow(ref c, "Target Pos", fr => { var v = ik.TargetPosition; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/tpos")) ik.TargetPosition = v; });
                LabelRow(ref c, "Target Offset", fr => { var v = ik.TargetOffset; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/toff")) ik.TargetOffset = v; });
                {
                    var r1 = c.Row(18);
                    Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Use Pole", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => ik.UsePole, v => ik.UsePole = v);
                }
                LabelRow(ref c, "Pole Path", fr => { string s = ik.PolePath; if (Gui.TextField(fr, ref s, "Scene Transform path (optional)", id + "/ppath")) ik.PolePath = s; });
                LabelRow(ref c, "Pole Pos", fr => { var v = ik.PolePosition; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/ppos")) ik.PolePosition = v; });
                LabelRow(ref c, "Pole Offset", fr => { var v = ik.PoleOffset; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/poff")) ik.PoleOffset = v; });
                LabelRow(ref c, "Weight", fr => { float v = ik.Weight; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/weight")) ik.Weight = Mathf.Clamp01(v); });
                break;
            case LookAtIKConstraint la:
                LabelRow(ref c, "Joint", fr => { string s = la.Joint; if (Gui.TextField(fr, ref s, "Skeleton joint path", id + "/joint")) la.Joint = s; });
                LabelRow(ref c, "Target Path", fr => { string s = la.TargetPath; if (Gui.TextField(fr, ref s, "Scene Transform path (optional)", id + "/tpath")) la.TargetPath = s; });
                LabelRow(ref c, "Target Pos", fr => { var v = la.TargetPosition; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/tpos")) la.TargetPosition = v; });
                LabelRow(ref c, "Target Offset", fr => { var v = la.TargetOffset; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/toff")) la.TargetOffset = v; });
                LabelRow(ref c, "Forward Axis", fr => { var v = la.ForwardAxis; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/fwd")) la.ForwardAxis = v; });
                LabelRow(ref c, "Up Axis", fr => { var v = la.UpAxis; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/up")) la.UpAxis = v; });
                {
                    var r1 = c.Row(18);
                    Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Use Pole (roll)", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => la.UsePole, v => la.UsePole = v);
                }
                LabelRow(ref c, "Pole Path", fr => { string s = la.PolePath; if (Gui.TextField(fr, ref s, "Scene Transform path (optional)", id + "/ppath")) la.PolePath = s; });
                LabelRow(ref c, "Pole Pos", fr => { var v = la.PolePosition; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/ppos")) la.PolePosition = v; });
                LabelRow(ref c, "Weight", fr => { float v = la.Weight; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/weight")) la.Weight = Mathf.Clamp01(v); });
                LabelRow(ref c, "Max Angle", fr => { float v = la.MaxAngleDegrees; if (Gui.FloatField(fr, ref v, 0.1f, "0.##", id + "/maxangle")) la.MaxAngleDegrees = MathF.Max(0f, v); });
                break;
            case FootGrounderConstraint fg:
                LabelRow(ref c, "Left Foot", fr => { string s = fg.LeftFootJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path", id + "/leftfoot")) fg.LeftFootJoint = s; });
                LabelRow(ref c, "Right Foot", fr => { string s = fg.RightFootJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path (optional)", id + "/rightfoot")) fg.RightFootJoint = s; });
                LabelRow(ref c, "Foot Offset", fr => { float v = fg.FootOffset; if (Gui.FloatField(fr, ref v, 0.005f, "0.###", id + "/footoffset")) fg.FootOffset = v; });
                LabelRow(ref c, "Snap Dist.", fr => { float v = fg.SnapDistance; if (Gui.FloatField(fr, ref v, 0.005f, "0.##", id + "/snap")) fg.SnapDistance = MathF.Max(0.001f, v); });
                LabelRow(ref c, "Ray Up", fr => { float v = fg.RayUp; if (Gui.FloatField(fr, ref v, 0.005f, "0.##", id + "/rayup")) fg.RayUp = MathF.Max(0f, v); });
                LabelRow(ref c, "Ray Length", fr => { float v = fg.RayLength; if (Gui.FloatField(fr, ref v, 0.005f, "0.##", id + "/raylen")) fg.RayLength = MathF.Max(0.01f, v); });
                LabelRow(ref c, "Weight", fr => { float v = fg.Weight; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/weight")) fg.Weight = Mathf.Clamp01(v); });
                LabelRow(ref c, "Layer Mask", fr => { float v = fg.LayerMask; if (Gui.FloatField(fr, ref v, 0.1f, "0", id + "/layermask")) fg.LayerMask = Mathf.Max(0, (int)MathF.Round(v)); });
                LabelRow(ref c, "Hip Joint", fr => { string s = fg.HipJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path (optional)", id + "/hip")) fg.HipJoint = s; });
                LabelRow(ref c, "Max Hip Drop", fr => { float v = fg.MaxPelvisDrop; if (Gui.FloatField(fr, ref v, 0.005f, "0.##", id + "/maxdrop")) fg.MaxPelvisDrop = MathF.Max(0f, v); });
                LabelRow(ref c, "Foot Rot.", fr => { float v = fg.FootRotationWeight; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/footrot")) fg.FootRotationWeight = Mathf.Clamp01(v); });
                LabelRow(ref c, "Foot Up Axis", fr => { var v = fg.FootUpAxis; if (Gui.Vec3Field(fr, ref v, 0.05f, id + "/footup")) fg.FootUpAxis = v; });
                LabelRow(ref c, "World Up", fr => { var v = fg.WorldUp; if (Gui.Vec3Field(fr, ref v, 0.05f, id + "/worldup")) fg.WorldUp = v; });
                break;
            case MultiBoneIKConstraint mb:
                LabelRow(ref c, "Root Joint", fr => { string s = mb.RootJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path", id + "/root")) mb.RootJoint = s; });
                LabelRow(ref c, "Tip Joint", fr => { string s = mb.TipJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path", id + "/tip")) mb.TipJoint = s; });
                LabelRow(ref c, "Target Path", fr => { string s = mb.TargetPath; if (Gui.TextField(fr, ref s, "Scene Transform path (optional)", id + "/tpath")) mb.TargetPath = s; });
                LabelRow(ref c, "Target Pos", fr => { var v = mb.TargetPosition; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/tpos")) mb.TargetPosition = v; });
                LabelRow(ref c, "Target Offset", fr => { var v = mb.TargetOffset; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/toff")) mb.TargetOffset = v; });
                LabelRow(ref c, "Iterations", fr => { float v = mb.Iterations; if (Gui.FloatField(fr, ref v, 0.2f, "0", id + "/iter")) mb.Iterations = Mathf.Clamp((int)MathF.Round(v), 1, 64); });
                LabelRow(ref c, "Tolerance", fr => { float v = mb.Tolerance; if (Gui.FloatField(fr, ref v, 0.001f, "0.###", id + "/tol")) mb.Tolerance = MathF.Max(0.0001f, v); });
                LabelRow(ref c, "Weight", fr => { float v = mb.Weight; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/weight")) mb.Weight = Mathf.Clamp01(v); });
                break;
            case SpringBoneConstraint sb:
                LabelRow(ref c, "Tip Joint", fr => { string s = sb.TipJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path", id + "/tip")) sb.TipJoint = s; });
                LabelRow(ref c, "Bone Count", fr => { float v = sb.BoneCount; if (Gui.FloatField(fr, ref v, 0.2f, "0", id + "/count")) sb.BoneCount = Mathf.Clamp((int)MathF.Round(v), 2, 32); });
                LabelRow(ref c, "Stiffness", fr => { float v = sb.Stiffness; if (Gui.FloatField(fr, ref v, 0.005f, "0.###", id + "/stiff")) sb.Stiffness = Mathf.Clamp01(v); });
                LabelRow(ref c, "Damping", fr => { float v = sb.Damping; if (Gui.FloatField(fr, ref v, 0.005f, "0.###", id + "/damp")) sb.Damping = Mathf.Clamp01(v); });
                LabelRow(ref c, "Gravity", fr => { float v = sb.Gravity; if (Gui.FloatField(fr, ref v, 0.02f, "0.##", id + "/grav")) sb.Gravity = v; });
                LabelRow(ref c, "Gravity Dir", fr => { var v = sb.GravityDirection; if (Gui.Vec3Field(fr, ref v, 0.02f, id + "/gdir")) sb.GravityDirection = v; });
                LabelRow(ref c, "Weight", fr => { float v = sb.Weight; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/weight")) sb.Weight = Mathf.Clamp01(v); });
                break;
            case RagdollConstraint rg:
                LabelRow(ref c, "Root Joint", fr => { string s = rg.RootJoint; if (Gui.TextField(fr, ref s, "Skeleton joint path (empty = root)", id + "/root")) rg.RootJoint = s; });
                LabelRow(ref c, "Blend", fr => { float v = rg.Blend; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/blend")) rg.Blend = Mathf.Clamp01(v); });
                LabelRow(ref c, "Gravity", fr => { var v = rg.Gravity; if (Gui.Vec3Field(fr, ref v, 0.05f, id + "/grav")) rg.Gravity = v; });
                LabelRow(ref c, "Damping", fr => { float v = rg.Damping; if (Gui.FloatField(fr, ref v, 0.005f, "0.###", id + "/damp")) rg.Damping = Mathf.Clamp01(v); });
                LabelRow(ref c, "Iterations", fr => { float v = rg.Iterations; if (Gui.FloatField(fr, ref v, 0.2f, "0", id + "/iter")) rg.Iterations = Mathf.Clamp((int)MathF.Round(v), 1, 16); });
                {
                    var r1 = c.Row(18);
                    Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Collide Ground", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => rg.CollideGround, v => rg.CollideGround = v);
                }
                LabelRow(ref c, "Collision Radius", fr => { float v = rg.CollisionRadius; if (Gui.FloatField(fr, ref v, 0.005f, "0.###", id + "/radius")) rg.CollisionRadius = MathF.Max(0f, v); });
                LabelRow(ref c, "Ray Up", fr => { float v = rg.RayUp; if (Gui.FloatField(fr, ref v, 0.005f, "0.##", id + "/rayup")) rg.RayUp = MathF.Max(0f, v); });
                LabelRow(ref c, "Ray Length", fr => { float v = rg.RayLength; if (Gui.FloatField(fr, ref v, 0.05f, "0.##", id + "/raylen")) rg.RayLength = MathF.Max(0.01f, v); });
                LabelRow(ref c, "Layer Mask", fr => { float v = rg.LayerMask; if (Gui.FloatField(fr, ref v, 0.1f, "0", id + "/layermask")) rg.LayerMask = Mathf.Max(0, (int)MathF.Round(v)); });
                break;
            case Rigidbody rb:
                LabelRow(ref c, "Mass", fr => { float v = rb.Mass; if (Gui.FloatField(fr, ref v, 0.02f, "0.##", id + "/mass")) rb.Mass = MathF.Max(0.01f, v); });
                LabelRow(ref c, "Drag", fr => { float v = rb.Drag; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/drag")) rb.Drag = MathF.Max(0, v); });
                LabelRow(ref c, "Angular Drag", fr => { float v = rb.AngularDrag; if (Gui.FloatField(fr, ref v, 0.01f, "0.##", id + "/adrag")) rb.AngularDrag = MathF.Max(0, v); });
                {
                    var r1 = c.Row(18);
                    Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Use Gravity", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => rb.UseGravity, v => rb.UseGravity = v);
                }
                {
                    var r1 = c.Row(18);
                    Gui.Label(new Rect(r1.x + 4, r1.y, 104, 18), "Is Kinematic", Theme.Text); ToggleProp(new Rect(r1.x + 110, r1.y, 18, 18), () => rb.IsKinematic, v => rb.IsKinematic = v);
                    Gui.Label(new Rect(r1.x + 140, r1.y, 90, 18), "Freeze Rot.", Theme.Text); ToggleProp(new Rect(r1.x + 212, r1.y, 18, 18), () => rb.FreezeRotation, v => rb.FreezeRotation = v);
                }
                break;
            case BoxCollider bc:
                LabelRow(ref c, "Size", fr => { var v = bc.Size; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/size")) bc.Size = v; });
                LabelRow(ref c, "Center", fr => { var v = bc.Center; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/ctr")) bc.Center = v; });
                { var rr = c.Row(18); Gui.Label(new Rect(rr.x + 4, rr.y, 104, 18), "Is Trigger", Theme.Text); ToggleProp(new Rect(rr.x + 110, rr.y, 18, 18), () => bc.IsTrigger, v => bc.IsTrigger = v); }
                break;
            case SphereCollider sc:
                LabelRow(ref c, "Radius", fr => { float v = sc.Radius; if (Gui.FloatField(fr, ref v, 0.01f, "0.###", id + "/r")) sc.Radius = MathF.Max(0.001f, v); });
                LabelRow(ref c, "Center", fr => { var v = sc.Center; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/ctr")) sc.Center = v; });
                { var rr = c.Row(18); Gui.Label(new Rect(rr.x + 4, rr.y, 104, 18), "Is Trigger", Theme.Text); ToggleProp(new Rect(rr.x + 110, rr.y, 18, 18), () => sc.IsTrigger, v => sc.IsTrigger = v); }
                break;
            case CapsuleCollider cc:
                LabelRow(ref c, "Radius", fr => { float v = cc.Radius; if (Gui.FloatField(fr, ref v, 0.01f, "0.###", id + "/r")) cc.Radius = MathF.Max(0.001f, v); });
                LabelRow(ref c, "Height", fr => { float v = cc.Height; if (Gui.FloatField(fr, ref v, 0.01f, "0.###", id + "/h")) cc.Height = MathF.Max(0.001f, v); });
                LabelRow(ref c, "Center", fr => { var v = cc.Center; if (Gui.Vec3Field(fr, ref v, 0.01f, id + "/ctr")) cc.Center = v; });
                { var rr = c.Row(18); Gui.Label(new Rect(rr.x + 4, rr.y, 104, 18), "Is Trigger", Theme.Text); ToggleProp(new Rect(rr.x + 110, rr.y, 18, 18), () => cc.IsTrigger, v => cc.IsTrigger = v); }
                break;
            case MeshCollider mc:
                { var rr = c.Row(18); Gui.Label(new Rect(rr.x + 4, rr.y, 104, 18), "Convex", Theme.Text); ToggleProp(new Rect(rr.x + 110, rr.y, 18, 18), () => mc.Convex, v => mc.Convex = v); }
                break;
        }
        c.Space(2);
    }

    /// <summary>Read-only object reference field with a type icon; clicking invokes onClick (e.g. reveals the asset).</summary>
    static void ObjectField(EditorApp app, Rect r, string display, int iconKind, Action onClick, string id = null)
    {
        if (id != null) _objectFieldRects[id] = r;
        bool hover = Gui.Hover(r);
        Gui.Box(r, hover ? Gui.ColFieldHover : Gui.ColField, Gui.ColFieldBorder, 2f);
        var ir = new Rect(r.x + 3, r.y + 2, r.height - 4, r.height - 4);
        switch (iconKind)
        {
            case 0: Icons.CubeOutline(ir, Color.Hex(0x93A9C6)); break;
            case 1: Icons.SphereOutline(ir, Color.Hex(0xD9B06A)); break;
            case 2: Icons.Curve(ir, Color.Hex(0xD8A64A)); break;
            default: Icons.File(ir, Color.Hex(0xA0A0A0), Color.Hex(0x606060)); break;
        }
        Gui.LabelClipped(new Rect(r.x + 4 + r.height, r.y, r.width - r.height - 22, r.height), display, Theme.Text);
        // small pick arrow
        D.Triangle(new Vector2(r.xMax - 12, r.y + r.height * 0.5f - 2), new Vector2(r.xMax - 5, r.y + r.height * 0.5f - 2), new Vector2(r.xMax - 8.5f, r.y + r.height * 0.5f + 3), Theme.TextDim);
        if (hover && In.LeftPressed) { Gui.Pressed(r); onClick?.Invoke(); }
    }

    // ================================================================== asset reference slot (picker dropdown + locate button)
    static readonly Dictionary<string, Rect> _assetPickerItems = new();
    static readonly Dictionary<string, Rect> _pingButtonRects = new();
    /// <summary>Screen rect of an entry of the asset picker popup (label = asset name, the "None (…)" label, or "@locate").</summary>
    public static bool TryGetAssetPickerItemRect(string fieldId, string label, out Rect rect)
    {
        rect = default;
        return fieldId != null && label != null && _assetPickerItems.TryGetValue(fieldId + "|" + label, out rect);
    }
    /// <summary>Screen rect of the ◎ locate ("ping in Project") button drawn at the right side of an asset reference field.</summary>
    public static bool TryGetPingButtonRect(string fieldId, out Rect rect)
    {
        rect = default;
        return fieldId != null && _pingButtonRects.TryGetValue(fieldId, out rect);
    }

    static void AssetKindIcon(AssetKind kind, Rect ir)
    {
        switch (kind)
        {
            case AssetKind.Material: Icons.SphereOutline(ir, Color.Hex(0xD9B06A)); break;
            case AssetKind.Model: Icons.CubeOutline(ir, Color.Hex(0x93A9C6)); break;
            case AssetKind.Animation: Icons.Curve(ir, Color.Hex(0xD8A64A)); break;
            case AssetKind.Shader: Icons.NodeGraph(ir, Color.Hex(0xE5A85C)); break;
            default: Icons.File(ir, Color.Hex(0xA0A0A0), Color.Hex(0x606060)); break;
        }
    }

    /// <summary>Draws the asset's GPU thumbnail inside r (with a neutral placeholder + kind icon when no thumbnail was generated).</summary>
    static void AssetThumb(EditorApp app, AssetEntry asset, Rect r, float radius = 3f)
    {
        int tid = app.GetThumbTextureId(asset);
        if (tid >= 0)
        {
            D.Rect(r, new Color(0, 0, 0, 0.25f), radius);
            D.Image(r, tid, Color.white, radius);
            D.Border(r, new Color(0, 0, 0, 0.5f), radius, 1f);
        }
        else
        {
            D.Rect(r, new Color(1, 1, 1, 0.06f), radius);
            D.Border(r, new Color(0, 0, 0, 0.4f), radius, 1f);
            float p = r.width * 0.16f;
            AssetKindIcon(asset.Kind, new Rect(r.x + p, r.y + p, r.width - p * 2, r.height - p * 2));
        }
    }

    /// <summary>Dropdown list of compatible assets for an asset reference slot: optional "Locate in Project" action, "None", then every asset of the accepted kinds — each row shows the asset's thumbnail.</summary>
    static void OpenAssetPicker(EditorApp app, Rect field, string fieldId, string currentGuid, AssetKind[] kinds, string title, string noneLabel,
        Action<AssetEntry> pick, Action onPing)
    {
        var assets = AssetDatabase.Entries.Where(e => !e.IsFolder && Array.IndexOf(kinds, e.Kind) >= 0).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var current = string.IsNullOrEmpty(currentGuid) ? null : AssetDatabase.GetEntry(currentGuid);
        const float rowH = 32f, pad = 4f, headerH = 21f, width = 250f, gapH = 7f, thumb = 26f;
        float h = pad + headerH + (current != null ? rowH + gapH : 0f) + (assets.Count + 1) * rowH + pad;
        var anchor = PopupAnchorAt(app, new Vector2(field.x, field.yMax + 6f), width, h);
        string key = "assetpick:" + fieldId;
        foreach (var k in _assetPickerItems.Keys.Where(k => k.StartsWith(fieldId + "|")).ToList()) _assetPickerItems.Remove(k);
        foreach (var k in _assetPickerThumbs.Keys.Where(k => k.StartsWith(fieldId + "|")).ToList()) _assetPickerThumbs.Remove(k);
        Gui.OpenPopup(key, anchor, width, pr =>
        {
            var bg = new Rect(pr.x, pr.y, pr.width, h);
            D.Shadow(bg, 4, 8, new Color(0, 0, 0, 0.45f));
            D.Rect(bg, Color.Hex(0x383838), 4f);
            D.Border(bg, Theme.Border, 4f, 1f);
            float y = bg.y + pad;
            Gui.LabelClipped(new Rect(bg.x + 11, y, bg.width - 22, headerH), title, Theme.TextDim, TextAlign.Left, 11);
            y += headerH;
            void Row(string rectKey, Action act, Action<Rect, bool> draw, bool isCurrent)
            {
                var row = new Rect(bg.x + 3, y, bg.width - 6, rowH - 1);
                y += rowH;
                bool hover = Gui.Hover(row);
                if (hover) D.Rect(row, Theme.Selection, 3f);
                else if (isCurrent) D.Rect(row, Theme.Selection.WithAlpha(0.55f), 3f);
                draw(row, hover);
                if (isCurrent)
                {
                    Color cc = hover ? Color.white : Color.Hex(0x9FCCFF);
                    D.Line(new Vector2(row.xMax - 20, row.center.y), new Vector2(row.xMax - 16, row.center.y + 4), 1.8f, cc);
                    D.Line(new Vector2(row.xMax - 16, row.center.y + 4), new Vector2(row.xMax - 9, row.center.y - 4), 1.8f, cc);
                }
                _assetPickerItems[fieldId + "|" + rectKey] = row;
                if (hover && In.LeftPressed) { Gui.Pressed(row); act(); Gui.RequestPopupClose(); }
            }
            Rect ThumbOf(Rect row) => new(row.x + 4, row.y + (row.height - thumb) * 0.5f, thumb, thumb);
            if (current != null)
            {
                Row("@locate", () => onPing?.Invoke(), (row, hov) =>
                {
                    Color c = hov ? Theme.SelectionText : Color.Hex(0x9FCCFF);
                    var cc = new Vector2(row.x + 4 + thumb * 0.5f, row.center.y);
                    D.Ring(cc, 5.5f, c, 1.4f); D.Circle(cc, 1.6f, c);
                    Gui.LabelClipped(new Rect(row.x + 4 + thumb + 8, row.y, row.width - thumb - 44, row.height), "Locate '" + current.Name + "' in Project", hov ? Theme.SelectionText : Theme.Text, TextAlign.Left, 12);
                }, false);
                D.Rect(new Rect(bg.x + 8, y + 2, bg.width - 16, 1), Color.Hex(0x4A4A4A));
                y += gapH;
            }
            Row(noneLabel, () => pick(null), (row, hov) =>
            {
                Color c = hov ? Theme.SelectionText : Theme.TextDim;
                var tr = ThumbOf(row);
                _assetPickerThumbs[fieldId + "|" + noneLabel] = tr;
                D.Rect(tr, new Color(1, 1, 1, 0.05f), 3f);
                D.Border(new Rect(tr.center.x - 6, tr.center.y - 6, 12, 12), c, 2f, 1.2f);
                Gui.LabelClipped(new Rect(row.x + 4 + thumb + 8, row.y, row.width - thumb - 44, row.height), noneLabel, hov ? Theme.SelectionText : Theme.Text, TextAlign.Left, 12);
            }, string.IsNullOrEmpty(currentGuid));
            foreach (var e in assets)
            {
                var asset = e;
                Row(asset.Name, () => pick(asset), (row, hov) =>
                {
                    var tr = ThumbOf(row);
                    _assetPickerThumbs[fieldId + "|" + asset.Name] = tr;
                    AssetThumb(app, asset, tr);
                    Gui.LabelClipped(new Rect(row.x + 4 + thumb + 8, row.y, row.width - thumb - 44, row.height), asset.Name, hov ? Theme.SelectionText : Theme.Text, TextAlign.Left, 12);
                }, string.Equals(asset.Guid, currentGuid, StringComparison.Ordinal));
            }
        }, h);
    }

    /// <summary>Inspector asset reference slot (Mesh / Material / Controller): clicking the field opens a dropdown picker of compatible
    /// assets (plus "None" and a "Locate in Project" action); the ◎ button pings the current asset in the Project panel without leaving
    /// the Inspector; dropping an asset onto the slot assigns it directly.</summary>
    static void AssetRefField(EditorApp app, Rect r, string display, int iconKind, string fieldId, string currentGuid, AssetKind[] kinds,
        string title, string noneLabel, Action<AssetEntry> pick, Action onPing)
    {
        if (fieldId != null) _objectFieldRects[fieldId] = r;
        bool has = !string.IsNullOrEmpty(currentGuid) && AssetDatabase.GetEntry(currentGuid) != null;
        bool hover = Gui.Hover(r);
        Gui.Box(r, hover ? Gui.ColFieldHover : Gui.ColField, Gui.ColFieldBorder, 2f);
        var ir = new Rect(r.x + 3, r.y + 2, r.height - 4, r.height - 4);
        switch (iconKind)
        {
            case 0: Icons.CubeOutline(ir, Color.Hex(0x93A9C6)); break;
            case 1: Icons.SphereOutline(ir, Color.Hex(0xD9B06A)); break;
            case 2: Icons.Curve(ir, Color.Hex(0xD8A64A)); break;
            default: Icons.File(ir, Color.Hex(0xA0A0A0), Color.Hex(0x606060)); break;
        }
        var pingR = new Rect(r.xMax - 35, r.y + 2, 17, r.height - 4);
        var arrowR = new Rect(r.xMax - 18, r.y + 2, 16, r.height - 4);
        if (fieldId != null) _pingButtonRects[fieldId] = pingR;
        bool pingHover = hover && pingR.Contains(In.MousePos);
        bool arrowHover = hover && !pingHover && arrowR.Contains(In.MousePos);
        if (pingHover) D.Rect(pingR, new Color(1, 1, 1, 0.16f), 3f);
        else if (arrowHover) D.Rect(arrowR, new Color(1, 1, 1, 0.10f), 3f);
        // ◎ locate (ping) glyph
        {
            Color pc = !has ? Theme.TextDisabled.WithAlpha(0.45f) : (pingHover ? Theme.TextBright : Theme.TextDim);
            var cc = new Vector2(pingR.center.x, pingR.center.y);
            D.Ring(cc, 4f, pc, 1.3f);
            D.Circle(cc, 1.2f, pc);
            D.Line(new Vector2(cc.x - 6.5f, cc.y), new Vector2(cc.x - 4f, cc.y), 1.3f, pc);
            D.Line(new Vector2(cc.x + 4f, cc.y), new Vector2(cc.x + 6.5f, cc.y), 1.3f, pc);
            D.Line(new Vector2(cc.x, cc.y - 6.5f), new Vector2(cc.x, cc.y - 4f), 1.3f, pc);
            D.Line(new Vector2(cc.x, cc.y + 4f), new Vector2(cc.x, cc.y + 6.5f), 1.3f, pc);
        }
        Gui.LabelClipped(new Rect(r.x + 4 + r.height, r.y, r.width - r.height - 42f, r.height), display, Theme.Text);
        // dropdown arrow
        D.Triangle(new Vector2(r.xMax - 13, r.y + r.height * 0.5f - 2), new Vector2(r.xMax - 5, r.y + r.height * 0.5f - 2), new Vector2(r.xMax - 9, r.y + r.height * 0.5f + 3), hover ? Theme.Text : Theme.TextDim);
        if (hover && In.LeftPressed)
        {
            Gui.Pressed(r);
            if (pingHover) { if (has) onPing?.Invoke(); }
            else OpenAssetPicker(app, r, fieldId ?? ("pick@" + (int)r.x + "," + (int)r.y), currentGuid, kinds, title, noneLabel, pick, onPing);
        }
    }

    // texture picker popup rows ("pick-albedo" etc.) for automated tests: popupId -> list of item rects (index 0 = None, then textures)
    static readonly Dictionary<string, List<Rect>> _mapPickerItems = new();
    public static bool TryGetMapPickerItemRect(string popupId, int index, out Rect rect)
    {
        rect = default;
        return popupId != null && _mapPickerItems.TryGetValue(popupId, out var list) && index >= 0 && index < list.Count && (rect = list[index]).width > 0;
    }

    /// <summary>Texture picker dropdown ("None" + every Texture asset with thumbnail). Row rects are recorded for tests.</summary>
    static void OpenTexturePicker(EditorApp app, Rect field, string popupId, string currentGuid, Action<AssetEntry> pick)
    {
        const float rowH = 34f, thumb = 28f, pad = 4f, width = 246f;
        var textures = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Texture).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        float h = (textures.Count + 1) * rowH + pad * 2;
        var anchor = new Rect(field.x, field.yMax + 2, 1, 0);
        Gui.OpenPopup(popupId, anchor, width, pr =>
        {
            var bg = new Rect(pr.x, pr.y, pr.width, h);
            D.Shadow(bg, 4, 8, new Color(0, 0, 0, 0.45f)); D.Rect(bg, Color.Hex(0x383838), 4f); D.Border(bg, Theme.Border, 4f, 1f);
            var rows = new List<Rect>();
            void Row(int idx, string text, Action act, AssetEntry tex, bool current)
            {
                var row = new Rect(bg.x + 3, bg.y + pad + idx * rowH, bg.width - 6, rowH - 1);
                rows.Add(row);
                bool hover = Gui.Hover(row);
                if (hover) D.Rect(row, Theme.Selection, 3f);
                else if (current) D.Rect(row, Theme.Selection.WithAlpha(0.45f), 3f);
                var tr = new Rect(row.x + 4, row.y + (row.height - thumb) * 0.5f, thumb, thumb);
                if (tex != null) AssetThumb(app, tex, tr);
                else
                {
                    D.Rect(tr, new Color(1, 1, 1, 0.05f), 3f);
                    Color c = hover ? Theme.SelectionText : Theme.TextDim;
                    D.Border(new Rect(tr.center.x - 6, tr.center.y - 6, 12, 12), c, 2f, 1.2f);
                }
                Gui.LabelClipped(new Rect(row.x + 4 + thumb + 8, row.y, row.width - thumb - 44, row.height), text, hover ? Theme.SelectionText : Theme.Text, TextAlign.Left, 12);
                if (hover && In.LeftPressed) { Gui.Pressed(row); act(); Gui.RequestPopupClose(); }
            }
            Row(0, "None", () => pick(null), null, string.IsNullOrEmpty(currentGuid));
            for (int i = 0; i < textures.Count; i++)
            {
                var tex = textures[i];
                Row(i + 1, tex.Name, () => pick(tex), tex, string.Equals(tex.Guid, currentGuid, StringComparison.OrdinalIgnoreCase));
            }
            _mapPickerItems[popupId] = rows;
        }, h);
    }

    /// <summary>Unity-style texture slot: thumbnail preview + asset name + kind + dropdown arrow; click opens the texture picker, dropping a Texture assigns it.</summary>
    static void TextureSlotField(EditorApp app, Rect r, string fieldId, string currentGuid, string noneLabel, Action<AssetEntry> pick)
    {
        if (fieldId != null) _objectFieldRects[fieldId] = r;
        var cur = string.IsNullOrEmpty(currentGuid) ? null : AssetDatabase.GetEntry(currentGuid);
        bool hover = Gui.Hover(r);
        Gui.Box(r, hover ? Gui.ColFieldHover : Gui.ColField, hover ? Theme.AccentLine.WithAlpha(0.85f) : Gui.ColFieldBorder, 3f);
        float th = MathF.Min(r.height - 6f, 38f);
        var tr = new Rect(r.x + 4, r.y + (r.height - th) * 0.5f, th, th);
        if (cur != null) AssetThumb(app, cur, tr);
        else
        {
            D.Rect(tr, new Color(1, 1, 1, 0.05f), 3f);
            D.Border(new Rect(tr.center.x - 6, tr.center.y - 6, 12, 12), Theme.TextDim, 2f, 1.2f);
        }
        float tx = tr.xMax + 8f, tw = r.xMax - tx - 18f;
        float half = r.height * 0.5f;
        Gui.LabelClipped(new Rect(tx, r.y + 2f, tw, half - 1f), cur != null ? cur.Name : noneLabel, cur != null ? Theme.Text : Theme.TextDim, TextAlign.Left, 12);
        if (cur != null)
            Gui.LabelClipped(new Rect(tx, r.y + half - 1f, tw, half - 1f), "Texture2D  ·  " + AssetDatabase.GetTextureSettings(cur.Guid).Type, Theme.TextDim, TextAlign.Left, 10);
        D.Triangle(new Vector2(r.xMax - 14, r.center.y - 3f), new Vector2(r.xMax - 5, r.center.y - 3f), new Vector2(r.xMax - 9.5f, r.center.y + 3f), hover ? Theme.Text : Theme.TextDim);
        if (app.TryDrop(r, out var dropped) && dropped.Kind == AssetKind.Texture) { pick(dropped); return; }
        if (hover && In.LeftPressed)
        {
            Gui.Pressed(r);
            OpenTexturePicker(app, r, fieldId ?? ("pick@" + (int)r.x + "," + (int)r.y), currentGuid, pick);
        }
    }

    static void MapField(EditorApp app, Rect r, MaterialData mat, string currentGuid, Action<string> assign, string fallbackLabel, string popupId, int iconKind)
        => TextureSlotField(app, r, popupId, currentGuid, fallbackLabel, e => assign(e?.Guid ?? ""));

    // ================================================================== asset inspector (import settings + material editor)
    static readonly int MaterialMapsKey = "mat/mainmaps".GetHashCode();
    static readonly int MaterialPropsKey = "mat/graphprops".GetHashCode();

    /// <summary>Shader Graph material section: Open Shader Graph, compile errors, exposed properties and UV tiling/offset.</summary>
    static bool DrawGraphMaterialInspector(EditorApp app, AssetEntry e, MaterialData mat, ShaderGraphData graph, AssetEntry shaderEntry, ref Gui.Cursor c)
    {
        bool dirty = false;
        float k = MathF.Max(1f, Gui.TextScale);
        {
            var openR = c.Row(24f * k);
            if (Gui.Button(new Rect(openR.x + 4, openR.y, 138f * k, 22f * k), "Open Shader Graph", false, ButtonStyle.Primary, "mat/open-graph"))
                app.OpenShaderGraph(shaderEntry);
        }
        string template = ShaderLibrary.GetRaw("GraphPBR") ?? "";
        var cres = ShaderGraphCompiler.Compile(graph, template);
        if (!cres.Ok)
        {
            var er = c.Row(28f * k);
            Gui.LabelClipped(new Rect(er.x + 4, er.y, er.width - 8, er.height), "Compile error: " + cres.ErrorText.Replace('\n', ' '), Color.Hex(0xF08A84), TextAlign.Left, 10);
        }
        c.Space(2f);

        // ---- Exposed Properties (collapsible section)
        bool propsOpen = !app.Collapsed.Contains(MaterialPropsKey);
        {
            var ph = c.Row(24f);
            D.Rect(ph, Color.Hex(0x333333), 3f);
            D.Rect(new Rect(ph.x, ph.yMax - 1, ph.width, 1), Theme.Border);
            bool phHover = Gui.Hover(ph);
            if (phHover && In.LeftPressed) { Gui.Pressed(ph); if (!app.Collapsed.Add(MaterialPropsKey)) app.Collapsed.Remove(MaterialPropsKey); propsOpen = !propsOpen; }
            Icons.Foldout(new Vector2(ph.x + 13, ph.center.y), propsOpen, phHover ? Theme.TextBright : Theme.Text);
            Gui.Label(new Rect(ph.x + 26, ph.y, ph.width - 30, ph.height), "Exposed Properties", Theme.TextBright, TextAlign.Left, 12);
        }
        if (propsOpen)
        {
            if (graph.Properties.Count == 0)
            {
                var rr = c.Row(18f);
                Gui.LabelClipped(new Rect(rr.x + 4, rr.y, rr.width - 8, rr.height), "This shader graph exposes no properties.", Theme.TextDim, TextAlign.Left, 11);
            }
            foreach (var prop in graph.Properties)
            {
                string fieldBase = "mat/gp/" + prop.Name;
                switch (prop.Type)
                {
                    case "Color":
                        LabelRow(ref c, prop.Label, fr =>
                        {
                            Color col = prop.ValueOf(mat);
                            if (Gui.ColorField(fr, ref col, true, fieldBase)) { mat.Props[prop.Name] = new Vector4(col.r, col.g, col.b, col.a); dirty = true; }
                        });
                        break;
                    case "Vector2":
                        LabelRow(ref c, prop.Label, fr =>
                        {
                            float hw = (fr.width - 3f) / 2f;
                            Vector4 v = prop.ValueOf(mat);
                            float x = v.x, y = v.y; bool ch = false;
                            if (Gui.FloatField(new Rect(fr.x, fr.y, hw, fr.height), ref x, 0.01f, "0.##", fieldBase + "/x")) ch = true;
                            if (Gui.FloatField(new Rect(fr.x + hw + 3f, fr.y, hw, fr.height), ref y, 0.01f, "0.##", fieldBase + "/y")) ch = true;
                            if (ch) { mat.Props[prop.Name] = new Vector4(x, y, 0f, 0f); dirty = true; }
                        });
                        break;
                    case "Texture2D":
                        LabelRow(ref c, prop.Label, fr =>
                        {
                            string cur = mat.Textures.TryGetValue(prop.Name, out var tg) ? tg : "";
                            MapField(app, fr, mat, cur, g =>
                            {
                                string old = mat.Textures.TryGetValue(prop.Name, out var og) ? og : "";
                                if (old == g) return;
                                if (string.IsNullOrEmpty(g)) mat.Textures.Remove(prop.Name); else mat.Textures[prop.Name] = g;
                                dirty = true;
                            }, "None (Texture)", "pick-graph/" + prop.Name, 3);
                        }, 44f);
                        break;
                    default:
                        SliderFieldRow(ref c, prop.Label, prop.ValueOf(mat).x, prop.Min, prop.Max, 0.005f, fieldBase,
                            v => { mat.Props[prop.Name] = new Vector4(Mathf.Clamp(v, prop.Min, prop.Max), 0f, 0f, 0f); dirty = true; }, "0.###");
                        break;
                }
            }
            c.Space(2f);
            LabelRow(ref c, "Tiling", fr =>
            {
                float hw = (fr.width - 3f) / 2f; float x = mat.Tiling.x, yy = mat.Tiling.y;
                if (Gui.FloatField(new Rect(fr.x, fr.y, hw, fr.height), ref x, 0.02f, "0.##", "mat/tx")) { mat.Tiling.x = x; dirty = true; }
                if (Gui.FloatField(new Rect(fr.x + hw + 3f, fr.y, hw, fr.height), ref yy, 0.02f, "0.##", "mat/ty")) { mat.Tiling.y = yy; dirty = true; }
            });
            LabelRow(ref c, "Offset", fr =>
            {
                float hw = (fr.width - 3f) / 2f; float x = mat.Offset.x, yy = mat.Offset.y;
                if (Gui.FloatField(new Rect(fr.x, fr.y, hw, fr.height), ref x, 0.005f, "0.##", "mat/ox")) { mat.Offset.x = x; dirty = true; }
                if (Gui.FloatField(new Rect(fr.x + hw + 3f, fr.y, hw, fr.height), ref yy, 0.005f, "0.##", "mat/oy")) { mat.Offset.y = yy; dirty = true; }
            });
        }
        c.Space(4f);
        {
            var hint = c.Row(16);
            Gui.LabelClipped(new Rect(hint.x + 4, hint.y, hint.width - 8, hint.height), "Surface inputs (Base Color, Normal, Emission, ...) are produced by the Shader Graph.", Theme.TextDim, TextAlign.Left, 10);
            var hint2 = c.Row(16);
            Gui.LabelClipped(new Rect(hint2.x + 4, hint2.y, hint2.width - 8, hint2.height), "Texture properties sample with their own import settings (wrap / filter / aniso).", Theme.TextDim, TextAlign.Left, 10);
        }
        return dirty;
    }

    /// <summary>Shader asset inspector: graph summary, compile status, Open Shader Graph / Create Material and the property list.</summary>
    static void DrawShaderAssetInspector(EditorApp app, AssetEntry e, Rect contentR, ref float y)
    {
        var graph = AssetDatabase.LoadShaderGraph(e.Guid);
        if (graph == null)
        {
            AssetInfoRow(ref y, contentR, "Source", "Raw WGSL / shader text asset");
            return;
        }
        AssetInfoRow(ref y, contentR, "Graph", $"{graph.Nodes.Count} nodes · {graph.Edges.Count} connections");
        AssetInfoRow(ref y, contentR, "Properties", graph.Properties.Count.ToString());
        var res = ShaderGraphCompiler.Compile(graph, ShaderLibrary.GetRaw("GraphPBR") ?? "");
        AssetInfoRow(ref y, contentR, "Compiled", res.Ok ? $"WGSL · {ShaderLibrary.ExpandText(res.Wgsl).Split('\n').Length} lines" : "Errors");
        if (!res.Ok)
        {
            var er = new Rect(contentR.x + 2, y, contentR.width - 4, 30);
            Gui.LabelClipped(er, res.ErrorText.Replace('\n', ' '), Color.Hex(0xF08A84), TextAlign.Left, 10);
            y += 34;
        }
        y += 2;
        if (Gui.Button(new Rect(contentR.x, y, 132, 22), "Open Shader Graph", false, ButtonStyle.Primary, "shader-open")) app.OpenShaderGraph(e);
        if (Gui.Button(new Rect(contentR.x + 138, y, 112, 22), "Create Material", false, ButtonStyle.Normal, "shader-create-mat")) app.CreateMaterialFromGraph(e);
        y += 30;
        var c = new Gui.Cursor(new Rect(contentR.x, y, contentR.width - 6, 10), 2f);
        AssetSectionHeader(ref c, "Exposed Properties");
        if (graph.Properties.Count == 0)
        {
            var rr = c.Row(18f);
            Gui.LabelClipped(new Rect(rr.x + 4, rr.y, rr.width - 8, rr.height), "No exposed properties", Theme.TextDisabled, TextAlign.Left, 11);
        }
        foreach (var p in graph.Properties)
        {
            var rr = c.Row(18f);
            var badge = new Rect(rr.x + 4, rr.y + 2, 16, 14);
            D.Rect(badge, SgPropertyBadgeColor(p).WithAlpha(0.85f), 2f);
            Gui.Label(badge, SgPropertyBadgeText(p), Color.Hex(0x151515), TextAlign.Center, 9);
            Gui.LabelClipped(new Rect(rr.x + 26, rr.y, rr.width - 112, rr.height), p.Name + (p.Label != p.Name ? "   (" + p.Label + ")" : ""), Theme.Text, TextAlign.Left, 11);
            Gui.Label(new Rect(rr.xMax - 80, rr.y, 78, rr.height), p.Type, Theme.TextDim, TextAlign.Right, 10);
        }
        y = c.Y + 2;
    }
    static string _animPendingGuid = ""; static bool _animPendingResample; static float _animPendingRate = 60f;

    static string FormatBytes(int bytes) => bytes >= 1024 * 1024 ? (bytes / (1024f * 1024f)).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
        : bytes >= 1024 ? (bytes / 1024f).ToString("0.0", CultureInfo.InvariantCulture) + " KB" : bytes + " B";

    static void AssetSectionHeader(ref Gui.Cursor c, string title)
    {
        var row = c.Row(22f);
        D.Rect(row, Color.Hex(0x333333), 3f);
        D.Rect(new Rect(row.x, row.yMax - 1, row.width, 1), Theme.Border);
        Gui.Label(new Rect(row.x + 8, row.y, row.width - 16, row.height), title, Theme.TextBright, TextAlign.Left, 12);
    }

    /// <summary>Slider + numeric field pair on one inspector row (Unity-style float slider).</summary>
    static bool SliderFieldRow(ref Gui.Cursor c, string label, float value, float min, float max, float speed, string id, Action<float> set, string fmt = "0.##")
    {
        bool changed = false;
        LabelRow(ref c, label, fr =>
        {
            float fw = 56f;
            var sl = new Rect(fr.x, fr.y + 2f, MathF.Max(20f, fr.width - fw - 8f), fr.height - 4f);
            float v = value;
            if (Gui.Slider(sl, ref v, min, max, id + "/s"))
            {
                v = Mathf.Clamp(v, min, max);
                if (MathF.Abs(v - value) > 1e-5f) { changed = true; set(v); }
            }
            else if (Gui.FloatField(new Rect(fr.xMax - fw, fr.y, fw, fr.height), ref v, speed, fmt, id + "/f"))
            {
                v = Mathf.Clamp(v, min, max);
                if (MathF.Abs(v - value) > 1e-5f) { changed = true; set(v); }
            }
        });
        return changed;
    }

    static void DrawAssetInspector(EditorApp app, Rect body)
    {
        var e = app.SelectedAsset;
        float estH = e.Kind == AssetKind.Material ? 720 : 640;
        var contentR = new Rect(body.x + 8, body.y + 6, body.width - 16, body.height - 12);
        float scroll = Gui.BeginScroll("asset-insp", contentR, estH);
        float y = contentR.y - scroll;
        void Separator() { D.Rect(new Rect(contentR.x, y, contentR.width, 1), Theme.Border); y += 7; }
        void Info(string k, string v) { Gui.Label(new Rect(contentR.x + 2, y, 92, 18), k, Theme.TextDim, TextAlign.Left, 11); Gui.LabelClipped(new Rect(contentR.x + 96, y, contentR.width - 96, 18), v, Theme.Text, TextAlign.Left, 11); y += 18; }

        // header: preview + name
        var thumb = new Rect(contentR.x, y, 76, 76);
        D.Rect(thumb, Color.Hex(0x1E1E1E), 3f);
        int tid = app.GetThumbTextureId(e);
        if (tid >= 0) D.Image(thumb, tid, Color.white, 3f);
        else if (e.Kind == AssetKind.Animation) Icons.Curve(new Rect(thumb.x + 12, thumb.y + 22, 52, 32), Color.Hex(0xD8A64A));
        else if (e.Kind == AssetKind.Scene) Icons.Cube(new Rect(thumb.x + 18, thumb.y + 18, 40, 40), Color.Hex(0x8FA7C4));
        else if (e.Kind == AssetKind.Shader) Icons.NodeGraph(new Rect(thumb.x + 14, thumb.y + 20, 48, 38), Color.Hex(0xE5A85C));
        else if (e.Kind == AssetKind.Controller) Icons.NodeGraph(new Rect(thumb.x + 14, thumb.y + 20, 48, 38), Color.Hex(0x54B45A));
        else Icons.File(new Rect(thumb.x + 24, thumb.y + 14, 28, 48), Color.Hex(0xC0C0C0), Color.Hex(0x707070));
        Gui.Label(new Rect(thumb.xMax + 8, thumb.y + 4, contentR.width - 84, 20), e.Name, Theme.TextBright, TextAlign.Left, 13);
        Gui.Label(new Rect(thumb.xMax + 8, thumb.y + 24, contentR.width - 84, 16), e.KindLabel, Theme.Blue, TextAlign.Left, 11);
        Gui.Label(new Rect(thumb.xMax + 8, thumb.y + 40, contentR.width - 84, 16), "GUID " + (e.Guid.Length > 10 ? e.Guid.Substring(0, 10) + "…" : e.Guid), Theme.TextDim, TextAlign.Left, 10);
        Gui.Label(new Rect(thumb.xMax + 8, thumb.y + 54, contentR.width - 84, 16), e.FileName, Theme.TextDim, TextAlign.Left, 10);
        y += 86;
        Separator();

        if (e.Kind == AssetKind.Material) { DrawMaterialInspector(app, e, contentR, ref y, scroll); Gui.EndScroll("asset-insp", contentR); return; }

        switch (e.Kind)
        {
            case AssetKind.Texture: DrawTextureAssetInspector(app, e, contentR, ref y); break;
            case AssetKind.Model: DrawModelAssetInspector(app, e, contentR, ref y); break;
            case AssetKind.Animation: DrawAnimationAssetInspector(app, e, contentR, ref y); break;
            case AssetKind.Shader: DrawShaderAssetInspector(app, e, contentR, ref y); break;
            case AssetKind.Controller: DrawControllerAssetInspector(app, e, contentR, ref y); break;
            case AssetKind.Scene:
                if (Gui.Button(new Rect(contentR.x, y + 6, 120, 22), "Open Scene")) app.LoadScene(e.RelativePath);
                y += 36;
                break;
        }
        Separator();
        Info("Path", e.RelativePath);
        Gui.EndScroll("asset-insp", contentR);
    }

    static void AssetInfoRow(ref float y, Rect contentR, string k, string v)
    {
        Gui.Label(new Rect(contentR.x + 2, y, 92, 18), k, Theme.TextDim, TextAlign.Left, 11);
        Gui.LabelClipped(new Rect(contentR.x + 96, y, contentR.width - 96, 18), v, Theme.Text, TextAlign.Left, 11);
        y += 18;
    }

    static void DrawControllerAssetInspector(EditorApp app, AssetEntry e, Rect contentR, ref float y)
    {
        var c = AssetDatabase.LoadController(e.Guid);
        if (c == null) { AssetInfoRow(ref y, contentR, "Controller", "Failed to load (.controller JSON)"); return; }
        AssetInfoRow(ref y, contentR, "Parameters", c.Parameters.Count.ToString());
        string states = c.States.Count + (c.States.Count > 0 ? "  (" + string.Join(", ", c.States.Take(4).Select(s => s.Name)) + (c.States.Count > 4 ? "…" : "") + ")" : "");
        AssetInfoRow(ref y, contentR, "States", states);
        AssetInfoRow(ref y, contentR, "Transitions", c.Transitions.Count.ToString());
        AssetInfoRow(ref y, contentR, "Default State", string.IsNullOrEmpty(c.DefaultState) ? "(none)" : c.DefaultState);
        y += 4;
        if (Gui.Button(new Rect(contentR.x, y, 116, 22), "Open Animator", false, ButtonStyle.Primary, "ctrl-open")) app.OpenAnimatorController(e);
        y += 30;
    }

    static void DrawTextureAssetInspector(EditorApp app, AssetEntry e, Rect contentR, ref float y)
    {
        var tex = AssetDatabase.LoadTexture(e.Guid);
        var art = AssetDatabase.LoadTexInfo(e.Guid);
        if (tex != null) AssetInfoRow(ref y, contentR, "Source", $"{tex.Width} x {tex.Height}  ·  PNG RGBA8");
        if (art != null)
        {
            AssetInfoRow(ref y, contentR, "Imported", art.Describe());
            AssetInfoRow(ref y, contentR, "Payload", FormatBytes(art.TotalBytes) + (art.IsCompressed ? $"  ·  {art.MipCount} mips" : "  ·  raw RGBA"));
        }
        else AssetInfoRow(ref y, contentR, "Imported", "Not imported (PNG sources only)");
        AssetInfoRow(ref y, contentR, "Backend", AssetDatabase.BackendProfile);

        // 128px preview
        if (tex != null)
        {
            var prev = new Rect(contentR.x, y + 4, 128, 128);
            D.Rect(prev, Color.Hex(0x1A1A1A), 3f);
            int ptid = app.GetThumbTextureId(e);
            if (ptid >= 0) D.Image(prev, ptid, Color.white, 3f);
            var cap = new Rect(prev.xMax + 10, prev.y + 4, MathF.Max(40f, contentR.width - 148), 120);
            var ps = AssetDatabase.GetTextureSettings(e.Guid);
            Gui.LabelClipped(new Rect(cap.x, cap.y, cap.width, 18), "Preview", Theme.TextDim, TextAlign.Left, 11);
            Gui.LabelClipped(new Rect(cap.x, cap.y + 20, cap.width, 18), "Decoded from the imported texture:", Theme.TextDim, TextAlign.Left, 10);
            Gui.LabelClipped(new Rect(cap.x, cap.y + 38, cap.width, 18), (art != null ? art.FormatLabel + "  ·  " : "") + ps.Filter + " · " + ps.Wrap, Theme.Text, TextAlign.Left, 11);
            y += 138;
        }

        var s = AssetDatabase.GetTextureSettings(e.Guid);
        bool changed = false, reimport = false, reset = false;
        var c = new Gui.Cursor(new Rect(contentR.x, y, contentR.width - 6, 10), 3f);
        AssetSectionHeader(ref c, "Import Settings");
        LabelRow(ref c, "Texture Type", fr =>
        {
            int ni = Gui.Dropdown(fr, TextureImportSettings.TypeNames, (int)s.Type, 0, "tex-type");
            if (ni != (int)s.Type && ni >= 0 && ni < TextureImportSettings.TypeNames.Length) { s.Type = (TextureType)ni; changed = true; }
        });
        if (s.Type == TextureType.UI) s.GenerateMipmaps = false;
        LabelRow(ref c, "Compression", fr =>
        {
            int ni = Gui.Dropdown(fr, TextureImportSettings.CompressionNames, (int)s.Compression, 0, "tex-compression");
            if (ni != (int)s.Compression && ni >= 0 && ni < TextureImportSettings.CompressionNames.Length) { s.Compression = (TextureCompressionMode)ni; changed = true; }
        });
        LabelRow(ref c, "Max Size", fr =>
        {
            var opts = TextureImportSettings.MaxSizeOptions.Select(v => v.ToString()).ToArray();
            int cur = Array.IndexOf(TextureImportSettings.MaxSizeOptions, s.MaxSize); if (cur < 0) cur = 4;
            int ni = Gui.Dropdown(fr, opts, cur, 0, "tex-maxsize");
            if (ni != cur && ni >= 0 && ni < opts.Length) { s.MaxSize = TextureImportSettings.MaxSizeOptions[ni]; changed = true; }
        });
        if (s.Type != TextureType.UI)
        {
            var rr = c.Row(20f);
            Gui.Label(new Rect(rr.x + 4, rr.y, 104, rr.height), "Generate Mipmaps", Theme.Text);
            bool gm = s.GenerateMipmaps;
            if (Gui.Toggle(new Rect(rr.x + 110, rr.y + 1, 18, 18), ref gm, "tex-mips")) { s.GenerateMipmaps = gm; changed = true; }
        }
        LabelRow(ref c, "Wrap Mode", fr =>
        {
            int ni = Gui.Dropdown(fr, TextureImportSettings.WrapNames, (int)s.Wrap, 0, "tex-wrap");
            if (ni != (int)s.Wrap && ni >= 0 && ni < TextureImportSettings.WrapNames.Length) { s.Wrap = (TextureWrapMode)ni; changed = true; }
        });
        LabelRow(ref c, "Filter Mode", fr =>
        {
            int ni = Gui.Dropdown(fr, TextureImportSettings.FilterNames, (int)s.Filter, 0, "tex-filter");
            if (ni != (int)s.Filter && ni >= 0 && ni < TextureImportSettings.FilterNames.Length) { s.Filter = (TextureFilterMode)ni; changed = true; }
        });
        LabelRow(ref c, "Aniso Level", fr =>
        {
            var opts = TextureImportSettings.AnisoOptions.Select(v => v.ToString()).ToArray();
            int cur = Array.IndexOf(TextureImportSettings.AnisoOptions, s.AnisoLevel); if (cur < 0) cur = 2;
            int ni = Gui.Dropdown(fr, opts, cur, 0, "tex-aniso");
            if (ni != cur && ni >= 0 && ni < opts.Length) { s.AnisoLevel = TextureImportSettings.AnisoOptions[ni]; changed = true; }
        });
        c.Space(2);
        var hint = c.Row(16f);
        Gui.LabelClipped(new Rect(hint.x + 4, hint.y, hint.width - 8, hint.height), "Automatic: format picked from type, alpha and backend.", Theme.TextDim, TextAlign.Left, 10);
        c.Space(2);
        var btn = c.Row(24f);
        if (Gui.Button(new Rect(btn.x + 4, btn.y, 84, 22), "Reimport", false, ButtonStyle.Normal, "tex-reimport")) reimport = true;
        if (Gui.Button(new Rect(btn.x + 94, btn.y, 66, 22), "Reset", false, ButtonStyle.Normal, "tex-reset")) reset = true;
        y = c.Y + 4;
        if (reset) AssetDatabase.SetTextureSettings(e.Guid, new TextureImportSettings());
        else if (changed) AssetDatabase.SetTextureSettings(e.Guid, s);
        else if (reimport) AssetDatabase.Reimport(e.Guid);
    }

    static void DrawModelAssetInspector(EditorApp app, AssetEntry e, Rect contentR, ref float y)
    {
        var model = AssetDatabase.LoadModel(e.Guid);
        var mesh = model?.Mesh ?? AssetDatabase.LoadMesh(e.Guid);
        if (mesh != null)
        {
            AssetInfoRow(ref y, contentR, "Vertices", mesh.Vertices.Length.ToString("N0"));
            AssetInfoRow(ref y, contentR, "Triangles", mesh.TriangleCount.ToString("N0"));
            AssetInfoRow(ref y, contentR, "Sub Meshes", mesh.SubMeshes.Count.ToString());
            AssetInfoRow(ref y, contentR, "Bounds", mesh.Bounds.size.ToString());
        }
        if (model != null)
        {
            AssetInfoRow(ref y, contentR, "Format", "glTF 2.0 (skinned model)");
            AssetInfoRow(ref y, contentR, "Skeleton", $"{model.Bones.Count} bones · {model.PaletteCount} joint slots");
            AssetInfoRow(ref y, contentR, "Animations", model.ClipNames.Count + " skeletal clip(s)");
            if (Gui.Button(new Rect(contentR.x, y + 4, 150, 22), "Instantiate in Scene", false, ButtonStyle.Primary, "model-instantiate"))
                app.InstantiateModelAsset(e);
            y += 32;
            if (model.Materials.Count > 0)
            {
                Gui.Label(new Rect(contentR.x + 2, y, contentR.width - 4, 16), "Embedded materials", Theme.TextDim, TextAlign.Left, 10);
                y += 16;
                for (int i = 0; i < model.Materials.Count; i++)
                {
                    var m = model.Materials[i];
                    Gui.LabelClipped(new Rect(contentR.x + 8, y, contentR.width - 12, 16), $"{i}: {m.Name}   metal {m.Metallic:0.##} · smooth {m.Smoothness:0.##} · {m.RenderingMode}", Theme.Text, TextAlign.Left, 10);
                    y += 16;
                }
                y += 2;
            }
            var clips = AssetDatabase.GetGeneratedClips(e.Guid);
            if (clips.Count > 0)
            {
                Gui.Label(new Rect(contentR.x + 2, y, contentR.width - 4, 16), "Skeletal animation clips (.anim next to the model)", Theme.TextDim, TextAlign.Left, 10);
                y += 16;
                int shown = 0;
                foreach (var ce in clips)
                {
                    if (shown >= 18) break;
                    var row = new Rect(contentR.x, y, contentR.width, 18);
                    Gui.LabelClipped(new Rect(row.x + 8, row.y, row.width - 84, row.height), ce.Name, Theme.Text, TextAlign.Left, 10);
                    if (Gui.Button(new Rect(row.xMax - 70, row.y, 66, 17), "Open", false, ButtonStyle.Normal, "model-clip/" + ce.Name))
                        app.OpenSkeletalClip(ce);
                    y += 18;
                    shown++;
                }
                if (clips.Count > shown)
                {
                    Gui.Label(new Rect(contentR.x + 8, y, contentR.width - 12, 16), $"+ {clips.Count - shown} more clip(s) in the Animations folder", Theme.TextDim, TextAlign.Left, 10);
                    y += 16;
                }
                y += 2;
            }
        }
        var s = AssetDatabase.GetModelSettings(e.Guid);
        bool changed = false, reimport = false, reset = false;
        var c = new Gui.Cursor(new Rect(contentR.x, y + 2, contentR.width - 6, 10), 3f);
        AssetSectionHeader(ref c, "Import Settings");
        LabelRow(ref c, "Scale Factor", fr =>
        {
            _objectFieldRects["model-scale"] = fr;
            float v = s.Scale;
            if (Gui.FloatField(fr, ref v, 0.002f, "0.###", "model-scale"))
            {
                v = Mathf.Clamp(v, 0.0001f, 1000f);
                if (MathF.Abs(v - s.Scale) > 1e-6f) { s.Scale = v; changed = true; }
            }
        });
        LabelRow(ref c, "Normals", fr =>
        {
            int ni = Gui.Dropdown(fr, ModelImportSettings.NormalModeNames, (int)s.Normals, 0, "model-normals");
            if (ni != (int)s.Normals && ni >= 0 && ni < ModelImportSettings.NormalModeNames.Length) { s.Normals = (ModelNormalMode)ni; changed = true; }
        });
        {
            var rr = c.Row(20f);
            Gui.Label(new Rect(rr.x + 4, rr.y, 104, rr.height), "Tangents", Theme.Text);
            bool tg = s.GenerateTangents;
            if (Gui.Toggle(new Rect(rr.x + 110, rr.y + 1, 18, 18), ref tg, "model-tangents")) { s.GenerateTangents = tg; changed = true; }
        }
        c.Space(2);
        var hint = c.Row(16f);
        Gui.LabelClipped(new Rect(hint.x + 4, hint.y, hint.width - 8, hint.height), model != null ? "Re-imports the glTF model, skeleton and extracted animation clips." : "Re-imports the OBJ and rebuilds the cached .mesh artifact.", Theme.TextDim, TextAlign.Left, 10);
        c.Space(2);
        var btn = c.Row(24f);
        if (Gui.Button(new Rect(btn.x + 4, btn.y, 84, 22), "Reimport", false, ButtonStyle.Normal, "model-reimport")) reimport = true;
        if (Gui.Button(new Rect(btn.x + 94, btn.y, 66, 22), "Reset", false, ButtonStyle.Normal, "model-reset")) reset = true;
        y = c.Y + 4;
        if (reset) AssetDatabase.SetModelSettings(e.Guid, new ModelImportSettings());
        else if (changed) AssetDatabase.SetModelSettings(e.Guid, s);
        else if (reimport) AssetDatabase.Reimport(e.Guid);
    }

    static void DrawAnimationAssetInspector(EditorApp app, AssetEntry e, Rect contentR, ref float y)
    {
        var clip = AssetDatabase.LoadClip(e.Guid);
        if (clip != null)
        {
            int keys = 0; foreach (var b in clip.Bindings) keys += b.Curve.Keys.Count;
            AssetInfoRow(ref y, contentR, "Length", clip.Length.ToString("0.00", CultureInfo.InvariantCulture) + " s");
            if (clip.HasSkeletonTracks)
            {
                int tkeys = 0; foreach (var t in clip.SkeletonTracks) tkeys += t.KeyCount;
                AssetInfoRow(ref y, contentR, "Type", "Skeletal (imported glTF)");
                AssetInfoRow(ref y, contentR, "Bone Tracks", clip.SkeletonTracks.Count.ToString());
                AssetInfoRow(ref y, contentR, "Keys", tkeys.ToString());
            }
            else
            {
                AssetInfoRow(ref y, contentR, "Bindings", clip.Bindings.Count.ToString());
                AssetInfoRow(ref y, contentR, "Keys", keys.ToString());
            }
            AssetInfoRow(ref y, contentR, "Sample Rate", clip.SampleRate.ToString("0.#", CultureInfo.InvariantCulture) + " fps");
            AssetInfoRow(ref y, contentR, "Loop", clip.Loop ? "Yes" : "No");
        }
        if (clip != null)
        {
            // ---- event frames (footsteps / hit frames / gameplay callbacks fired by AnimatorRuntime & controller states)
            var ec = new Gui.Cursor(new Rect(contentR.x, y + 2, contentR.width - 6, 10), 3f);
            AssetSectionHeader(ref ec, "Events");
            for (int i = 0; i < clip.Events.Count; i++)
            {
                var ev = clip.Events[i];
                var row = ec.Row(20f);
                float t = ev.Time; string nm = ev.Name ?? "";
                bool changed = false, removed = false;
                if (Gui.FloatField(new Rect(row.x + 4, row.y, 58, 18), ref t, 0.01f, "0.00", $"anim-ev-time/{i}")) changed = true;
                if (Gui.TextField(new Rect(row.x + 66, row.y, MathF.Max(30f, row.width - 66 - 26f), 18), ref nm, "Event name", $"anim-ev-name/{i}") && nm != ev.Name) changed = true;
                if (Gui.Button(new Rect(row.xMax - 20, row.y, 20, 18), "x", false, ButtonStyle.Normal, $"anim-ev-del/{i}")) removed = true;
                if (changed || removed)
                {
                    string before = EditorApp.ClipJson(clip);
                    if (changed) { ev.Time = Mathf.Max(0f, t); ev.Name = nm ?? ""; }
                    if (removed) clip.Events.RemoveAt(i);
                    string after = EditorApp.ClipJson(clip);
                    AssetDatabase.SaveClip(e.Guid, clip);
                    app.PushAssetUndo(UndoKind.Animation, e.Guid, before, after, "Edit Animation Events");
                    app.NotifyClipReloadedFromDisk(e.Guid);
                    if (removed) break;
                }
            }
            if (clip.Events.Count == 0)
            {
                var evHint = ec.Row(16f);
                Gui.LabelClipped(new Rect(evHint.x + 4, evHint.y, evHint.width - 8, 16), "No event frames. Add one to fire callbacks while the clip plays.", Theme.TextDim, TextAlign.Left, 10);
            }
            var addRow = ec.Row(22f);
            if (Gui.Button(new Rect(addRow.x + 4, addRow.y, 92, 20), "+ Add Event", false, ButtonStyle.Normal, "anim-ev-add"))
            {
                string before = EditorApp.ClipJson(clip);
                clip.Events.Add(new AnimationClipEvent(clip.Length * 0.5f, "Event"));
                string after = EditorApp.ClipJson(clip);
                AssetDatabase.SaveClip(e.Guid, clip);
                app.PushAssetUndo(UndoKind.Animation, e.Guid, before, after, "Edit Animation Events");
                app.NotifyClipReloadedFromDisk(e.Guid);
            }
            ec.Space(2f);
            y = ec.Y + 2f;
        }
        var s = AssetDatabase.GetAnimationSettings(e.Guid);
        if (_animPendingGuid != e.Guid) { _animPendingGuid = e.Guid; _animPendingResample = s.ResampleCurves; _animPendingRate = s.SampleRate; }
        bool apply = false, reset = false, loopChanged = false;
        var c = new Gui.Cursor(new Rect(contentR.x, y + 2, contentR.width - 6, 10), 3f);
        AssetSectionHeader(ref c, "Import Settings");
        {
            var rr = c.Row(20f);
            Gui.Label(new Rect(rr.x + 4, rr.y, 104, rr.height), "Loop Time", Theme.Text);
            bool lp = s.Loop;
            if (Gui.Toggle(new Rect(rr.x + 110, rr.y + 1, 18, 18), ref lp, "anim-loop")) { s.Loop = lp; loopChanged = true; }
        }
        {
            var rr = c.Row(20f);
            Gui.Label(new Rect(rr.x + 4, rr.y, 104, rr.height), "Resample Curves", Theme.Text);
            bool rc = _animPendingResample;
            if (Gui.Toggle(new Rect(rr.x + 110, rr.y + 1, 18, 18), ref rc, "anim-resample")) _animPendingResample = rc;
        }
        if (_animPendingResample)
        {
            LabelRow(ref c, "Sample Rate", fr =>
            {
                var opts = AnimationImportSettings.SampleRateOptions.Select(v => v.ToString("0", CultureInfo.InvariantCulture) + " fps").ToArray();
                int cur = Array.IndexOf(AnimationImportSettings.SampleRateOptions, _animPendingRate); if (cur < 0) cur = 2;
                int ni = Gui.Dropdown(fr, opts, cur, 0, "anim-rate");
                if (ni != cur && ni >= 0 && ni < opts.Length) _animPendingRate = AnimationImportSettings.SampleRateOptions[ni];
            });
        }
        c.Space(2);
        var hint = c.Row(16f);
        Gui.LabelClipped(new Rect(hint.x + 4, hint.y, hint.width - 8, hint.height), clip != null && clip.HasSkeletonTracks ? "Imported skeletal clip: bone tracks are baked from the glTF animation." : "Resample bakes curves to linear keys (destructive).", Theme.TextDim, TextAlign.Left, 10);
        c.Space(2);
        var btn = c.Row(24f);
        if (Gui.Button(new Rect(btn.x + 4, btn.y, 84, 22), "Apply", false, ButtonStyle.Primary, "anim-apply")) apply = true;
        if (Gui.Button(new Rect(btn.x + 94, btn.y, 66, 22), "Reset", false, ButtonStyle.Normal, "anim-reset")) reset = true;
        if (Gui.Button(new Rect(btn.x + 170, btn.y, 172, 22), "Open in Animation Editor", false, ButtonStyle.Normal, "anim-open")) app.OpenAnimationPanelFor(e, app.SelectedObject);
        y = c.Y + 4;
        if (reset)
        {
            s = new AnimationImportSettings { Loop = clip?.Loop ?? true, ResampleCurves = false, SampleRate = clip?.SampleRate ?? 60f };
            _animPendingGuid = ""; _animPendingResample = false; _animPendingRate = s.SampleRate;
            AssetDatabase.SetAnimationSettings(e.Guid, s, applyToClip: true);
        }
        else if (apply)
        {
            s.ResampleCurves = _animPendingResample; s.SampleRate = _animPendingRate;
            _animPendingGuid = "";
            AssetDatabase.SetAnimationSettings(e.Guid, s, applyToClip: true);
        }
        else if (loopChanged) AssetDatabase.SetAnimationSettings(e.Guid, s, applyToClip: true);
    }

    /// <summary>Unity Standard-like material editor: Shader, Rendering Mode (+ Cutout cutoff / Double Sided) and a "Main Maps" section with colour fields, texture slots, and slider+number rows.</summary>
    static void DrawMaterialInspector(EditorApp app, AssetEntry e, Rect contentR, ref float y, float scroll)
    {
        var mat = AssetDatabase.LoadMaterial(e.Guid);
        if (mat == null) return;
        app.TrackMaterialBaseline(e.Guid, mat);
        var c = new Gui.Cursor(new Rect(contentR.x, y, contentR.width - 4, contentR.height), 2f);
        bool dirty = false;

        // ---- Shader: built-in Standard + every Shader Graph asset in the project
        var graphs = AssetDatabase.Entries.Where(en => !en.IsFolder && en.Kind == AssetKind.Shader && en.Extension == ".shadergraph")
            .OrderBy(en => en.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var shaderOptions = new List<string> { "Standard" };
        foreach (var ge in graphs) shaderOptions.Add(ge.Name);
        int shaderIdx = 0;
        if (!mat.IsStandardShader)
        {
            int gi = graphs.FindIndex(ge => ge.Guid == mat.Shader);
            if (gi >= 0) shaderIdx = gi + 1;
        }
        LabelRow(ref c, "Shader", fr =>
        {
            int ni = Gui.Dropdown(fr, shaderOptions.ToArray(), shaderIdx, 0, "mat/shader");
            if (ni != shaderIdx && ni >= 0 && ni < shaderOptions.Count)
            {
                mat.Shader = ni == 0 ? "Standard" : graphs[ni - 1].Guid;
                dirty = true;
            }
        });
        var shaderEntry = mat.IsStandardShader ? null : graphs.FirstOrDefault(ge => ge.Guid == mat.Shader);
        var graph = shaderEntry != null ? AssetDatabase.LoadShaderGraph(shaderEntry.Guid) : null;
        if (!mat.IsStandardShader && graph == null)
        {
            var wr = c.Row(16f);
            Gui.LabelClipped(new Rect(wr.x + 4, wr.y, wr.width - 8, wr.height), "Missing shader graph — rendering with the built-in Standard shader.", Theme.Yellow, TextAlign.Left, 10);
        }
        // ---- Rendering Mode
        LabelRow(ref c, "Rendering Mode", fr =>
        {
            int idx = MaterialData.RenderingModeIndex(mat.RenderingMode);
            int ni = Gui.Dropdown(fr, MaterialData.RenderingModeNames, idx, 0, "mat/render-mode");
            if (ni != idx && ni >= 0 && ni < MaterialData.RenderingModeNames.Length) { mat.RenderingMode = MaterialData.RenderingModeNames[ni]; dirty = true; }
        });
        if (mat.RenderingMode == "Cutout")
            SliderFieldRow(ref c, "Alpha Cutoff", mat.AlphaCutoff, 0.01f, 0.99f, 0.004f, "mat/cutoff", v => { mat.AlphaCutoff = Mathf.Clamp(v, 0.001f, 0.999f); dirty = true; });
        {
            var rr = c.Row(20f);
            Gui.Label(new Rect(rr.x + 4, rr.y, 104, rr.height), "Double Sided", Theme.Text);
            bool ds = mat.DoubleSided;
            if (Gui.Toggle(new Rect(rr.x + 110, rr.y + 1, 18, 18), ref ds, "mat/double-sided")) { mat.DoubleSided = ds; dirty = true; }
        }
        c.Space(2);

        // ---- Shader Graph material: exposed properties from the graph (colour / float sliders / vector 2 / texture slots)
        if (graph != null)
        {
            if (DrawGraphMaterialInspector(app, e, mat, graph, shaderEntry, ref c)) app.SaveMaterialLive(e.Guid, mat);
            return;
        }

        // ---- Main Maps (collapsible section like Unity's material inspector)
        bool mapsOpen = !app.Collapsed.Contains(MaterialMapsKey);
        var mh = c.Row(24f);
        D.Rect(mh, Color.Hex(0x333333), 3f);
        D.Rect(new Rect(mh.x, mh.yMax - 1, mh.width, 1), Theme.Border);
        bool mhHover = Gui.Hover(mh);
        if (mhHover && In.LeftPressed) { Gui.Pressed(mh); if (!app.Collapsed.Add(MaterialMapsKey)) app.Collapsed.Remove(MaterialMapsKey); mapsOpen = !mapsOpen; }
        Icons.Foldout(new Vector2(mh.x + 13, mh.center.y), mapsOpen, mhHover ? Theme.TextBright : Theme.Text);
        Gui.Label(new Rect(mh.x + 26, mh.y, mh.width - 30, mh.height), "Main Maps", Theme.TextBright, TextAlign.Left, 12);
        if (mapsOpen)
        {
            LabelRow(ref c, "Albedo", fr => { var col = mat.AlbedoColor; if (Gui.ColorField(fr, ref col, true, "mat/albedo")) { mat.AlbedoColor = col; dirty = true; } });
            LabelRow(ref c, "Albedo Map", fr => MapField(app, fr, mat, mat.AlbedoMap, g => { if (mat.AlbedoMap != g) { mat.AlbedoMap = g; dirty = true; } }, "None (Texture)", "pick-albedo", 3), 44f);
            SliderFieldRow(ref c, "Metallic", mat.Metallic, 0f, 1f, 0.005f, "mat/metal", v => { mat.Metallic = Mathf.Clamp01(v); dirty = true; });
            SliderFieldRow(ref c, "Smoothness", mat.Smoothness, 0f, 1f, 0.005f, "mat/smooth", v => { mat.Smoothness = Mathf.Clamp01(v); dirty = true; });
            LabelRow(ref c, "Normal Map", fr => MapField(app, fr, mat, mat.NormalMap, g => { if (mat.NormalMap != g) { mat.NormalMap = g; dirty = true; } }, "None (Normal)", "pick-normal", 3), 44f);
            SliderFieldRow(ref c, "Normal Scale", mat.NormalScale, 0f, 2f, 0.01f, "mat/ns", v => { mat.NormalScale = v; dirty = true; });
            LabelRow(ref c, "Occlusion Map", fr => MapField(app, fr, mat, mat.OrmMap, g => { if (mat.OrmMap != g) { mat.OrmMap = g; dirty = true; } }, "None (ORM)", "pick-orm", 3), 44f);
            SliderFieldRow(ref c, "Occlusion Str.", mat.OcclusionStrength, 0f, 1f, 0.005f, "mat/occ", v => { mat.OcclusionStrength = Mathf.Clamp01(v); dirty = true; });
            // Emission: enable toggle + colour (dimmed when off, like Unity's emission checkbox) + intensity
            {
                var rr = c.Row(20f);
                bool emOn = mat.EmissionIntensity > 0.0001f;
                bool ne = emOn;
                if (Gui.Toggle(new Rect(rr.x + 4, rr.y + 1, 18, 18), ref ne, "mat/emission-on")) { mat.EmissionIntensity = ne ? MathF.Max(0.25f, mat.EmissionIntensity) : 0f; dirty = true; }
                Gui.Label(new Rect(rr.x + 28, rr.y, 76, rr.height), "Emission", emOn ? Theme.Text : Theme.TextDim);
                var cr = new Rect(rr.x + 110, rr.y + 1, rr.width - 112, 18);
                if (emOn) { var col = mat.EmissionColor; if (Gui.ColorField(cr, ref col, false, "mat/emis")) { mat.EmissionColor = col; dirty = true; } }
                else { Gui.Box(cr, Color.Hex(0x1A1A1A), Gui.ColFieldBorder, 2f); Gui.Label(new Rect(cr.x + 6, cr.y, cr.width - 10, cr.height), "Off", Theme.TextDisabled, TextAlign.Left, 11); }
            }
            if (mat.EmissionIntensity > 0.0001f)
            {
                SliderFieldRow(ref c, "Emission Int.", mat.EmissionIntensity, 0f, 10f, 0.02f, "mat/emisi", v => { mat.EmissionIntensity = MathF.Max(0f, v); dirty = true; });
                LabelRow(ref c, "Emissive Map", fr => MapField(app, fr, mat, mat.EmissiveMap, g => { if (mat.EmissiveMap != g) { mat.EmissiveMap = g; dirty = true; } }, "None (Emission)", "pick-emission", 3), 44f);
            }
            c.Space(2);
            LabelRow(ref c, "Tiling", fr =>
            {
                float hw = (fr.width - 3) / 2f; float x = mat.Tiling.x, yy = mat.Tiling.y;
                if (Gui.FloatField(new Rect(fr.x, fr.y, hw, fr.height), ref x, 0.02f, "0.##", "mat/tx")) { mat.Tiling.x = x; dirty = true; }
                if (Gui.FloatField(new Rect(fr.x + hw + 3, fr.y, hw, fr.height), ref yy, 0.02f, "0.##", "mat/ty")) { mat.Tiling.y = yy; dirty = true; }
            });
            LabelRow(ref c, "Offset", fr =>
            {
                float hw = (fr.width - 3) / 2f; float x = mat.Offset.x, yy = mat.Offset.y;
                if (Gui.FloatField(new Rect(fr.x, fr.y, hw, fr.height), ref x, 0.005f, "0.##", "mat/ox")) { mat.Offset.x = x; dirty = true; }
                if (Gui.FloatField(new Rect(fr.x + hw + 3, fr.y, hw, fr.height), ref yy, 0.005f, "0.##", "mat/oy")) { mat.Offset.y = yy; dirty = true; }
            });
        }
        c.Space(4);
        var hint = c.Row(16);
        Gui.LabelClipped(new Rect(hint.x + 4, hint.y, hint.width - 8, hint.height), "ORM map: R = Occlusion, G = Roughness, B = Metallic.", Theme.TextDim, TextAlign.Left, 10);
        var hint2 = c.Row(16);
        Gui.LabelClipped(new Rect(hint2.x + 4, hint2.y, hint2.width - 8, hint2.height), "Sampling (wrap / filter / aniso) follows each map's import settings.", Theme.TextDim, TextAlign.Left, 10);
        if (dirty) app.SaveMaterialLive(e.Guid, mat);
    }

    // ================================================================== animation panel
    static Rect _cAnimDope, _cAnimCurve, _cAnimRuler;
    static float _cValMin, _cValMax, _cTimeMax;
    static bool _cScrubbing;

    static void DrawAnimationPanel(EditorApp app, Rect r)
    {
        PanelFrame(r, Theme.BgPanel);

        // ---- toolbar
        bool clipLoopTemp = app.AnimClip?.Loop ?? false;
        var tool = new Rect(r.x + 1, r.y + 1, r.width - 2, 24);
        D.Rect(tool, Color.Hex(0x333333));
        D.Rect(new Rect(tool.x, tool.yMax - 1, tool.width, 1), Theme.Border);
        var clips = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Animation).ToList();
        var clipNames = clips.Select(c => c.Name).ToArray();
        int curClip = clips.FindIndex(c => c.Guid == app.AnimClipGuid);
        float tx = tool.x + 4;
        // When no clip is loaded the list starts with a neutral placeholder row: the panel must NOT attach an Animator to the
        // selected object just because the dropdown defaults to its first entry — only an explicit pick loads a clip.
        string[] clipOpts = clips.Count == 0 ? new[] { "No Clips" } : (curClip < 0 ? new[] { "Select Clip..." }.Concat(clipNames).ToArray() : clipNames);
        int selClipIdx = curClip < 0 ? 0 : curClip;
        int pickedClipIdx = Gui.Dropdown(new Rect(tx, tool.y + 2, 112, 20), clipOpts, selClipIdx, 130, "anim-clip");
        if (clips.Count > 0)
        {
            int newClip = curClip < 0 ? pickedClipIdx - 1 : pickedClipIdx;
            if (newClip >= 0 && newClip < clips.Count && newClip != curClip)
                app.SetAnimClip(clips[newClip].Guid, curClip < 0 ? app.SelectedObject : (app.AnimationTarget ?? app.SelectedObject));
        }
        tx += 116;
        // play / pause
        var playB = new Rect(tx, tool.y + 2, 24, 20);
        bool ph = Gui.Hover(playB);
        if (app.AnimPlaying) D.Rect(playB, Color.Hex(0x2E6DB4), 2f);
        else if (ph) D.Rect(playB, new Color(1, 1, 1, 0.1f), 2f);
        if (app.AnimPlaying) Icons.Pause(new Rect(playB.x + 4, playB.y + 2, 16, 16), Color.white); else Icons.Play(new Rect(playB.x + 4, playB.y + 2, 16, 16), app.AnimClip != null ? Theme.Text : Theme.TextDisabled);
        if (ph && In.LeftPressed) { Gui.Pressed(playB); if (app.AnimClip != null) { app.AnimPlaying = !app.AnimPlaying; app.ResumeAnimPreview(); } }
        tx += 28;
        // time field
        float t = app.AnimTime;
        if (Gui.FloatField(new Rect(tx, tool.y + 2, 44, 20), ref t, 0.01f, "0.00", "anim-time"))
        {
            app.ResumeAnimPreview();
            app.AnimTime = Mathf.Clamp(t, 0, app.AnimClip?.Length ?? 0); app.AnimPlaying = false; app.SampleAnimation();
        }
        tx += 48;
        string lenStr = app.AnimClip != null ? $"/ {app.AnimClip.Length:0.00}s" : "";
        Gui.Label(new Rect(tx, tool.y, 46, 24), lenStr, Theme.TextDim, TextAlign.Left, 10);
        // sample rate / loop right side
        if (app.AnimClip != null)
        {
            var loopR = new Rect(tool.xMax - 44, tool.y + 3, 14, 18);
            if (Gui.Toggle(loopR, ref clipLoopTemp)) { app.AnimClip.Loop = clipLoopTemp; app.MarkAnimDirty(); }
            Gui.Label(new Rect(tool.xMax - 28, tool.y, 26, 24), "Loop", Theme.TextDim, TextAlign.Left, 10);
        }

        var body = new Rect(r.x + 1, tool.yMax + 1, r.width - 2, r.yMax - tool.yMax - 2);
        if (app.AnimClip == null)
        {
            Gui.Label(new Rect(body.x, body.y + body.height * 0.35f, body.width, 20), "No animation clip selected", Theme.TextDim, TextAlign.Center, 12);
            if (clips.Count > 0 && Gui.Button(new Rect(body.center.x - 70, body.y + body.height * 0.35f + 28, 140, 22), "Open " + clips[0].Name))
                app.SetAnimClip(clips[0].Guid, app.SelectedObject);
            return;
        }
        var clip = app.AnimClip;
        float len = MathF.Max(0.01f, clip.Length);
        if (clip.HasSkeletonTracks && clip.Bindings.Count == 0)
        {
            DrawSkeletalClipBody(app, body, clip);
            return;
        }
        float propsW = 112;
        var propsR = new Rect(body.x, body.y, propsW, body.height);
        D.Rect(propsR, Color.Hex(0x272727));
        D.Rect(new Rect(propsR.xMax - 1, propsR.y, 1, propsR.height), Theme.Border);
        float rowH = 22f;
        // ---- property list
        float pscroll = Gui.BeginScroll("anim-props", propsR, clip.Bindings.Count * rowH + 6);
        for (int i = 0; i < clip.Bindings.Count; i++)
        {
            var b = clip.Bindings[i];
            var row = new Rect(propsR.x + 1, propsR.y + 3 + i * rowH - pscroll, propsR.width - 2, rowH - 2);
            bool sel = app.AnimSelectedBinding == i;
            bool hover = Gui.Hover(row);
            if (sel) D.Rect(row, Theme.Selection, 2f);
            else if (hover) D.Rect(row, new Color(1, 1, 1, 0.06f), 2f);
            Color axisCol = AnimatedPropertyInfo.CurveColor(b.Property);
            Gui.Label(new Rect(row.x + 6, row.y, row.width - 8, 12), AnimatedPropertyInfo.DisplayName(b.Property), sel ? Theme.SelectionText : axisCol, TextAlign.Left, 10);
            Gui.LabelClipped(new Rect(row.x + 6, row.y + 10, row.width - 8, 11), string.IsNullOrEmpty(b.Path) ? "(self)" : b.Path, Theme.TextDim, TextAlign.Left, 9);
            if (hover && In.LeftPressed) { Gui.Pressed(row); app.AnimSelectedBinding = i; app.AnimSelectedKey = -1; }
        }
        Gui.EndScroll("anim-props", propsR);

        // ---- timeline layout
        float tlX = propsR.xMax + 6, tlW = body.xMax - tlX - 6;
        float bodyH = body.height;
        float dopeH = MathF.Max(70, bodyH * 0.42f);
        var dope = new Rect(tlX, body.y + 4, tlW, dopeH);
        var curve = new Rect(tlX, dope.yMax + 8, tlW, body.yMax - dope.yMax - 12);
        _cAnimDope = dope; _cAnimCurve = curve;
        float padL = 4, padR = 8;
        float t2x(float time) => dope.x + padL + (dope.width - padL - padR) * (time / _cTimeMax);
        float x2t(float x) => Mathf.Clamp(((x - dope.x - padL) / (dope.width - padL - padR)) * _cTimeMax, 0, _cTimeMax);
        _cTimeMax = MathF.Max(len * 1.02f, 0.1f);

        // ---- dope sheet
        D.Rect(dope, Color.Hex(0x242424));
        D.Border(dope, Theme.Border, 2f);
        _cAnimRuler = new Rect(dope.x, dope.y, dope.width, 15);
        D.Rect(new Rect(dope.x + 1, dope.y + 1, dope.width - 2, 14), Color.Hex(0x2E2E2E));
        // ruler ticks
        float step = len <= 1.2f ? 0.1f : len <= 3f ? 0.25f : len <= 6f ? 0.5f : 1f;
        for (float tt = 0; tt <= _cTimeMax + 1e-4f; tt += step)
        {
            float xx = t2x(tt);
            bool major = MathF.Abs(MathF.Round(tt / (step * 2f)) * step * 2f - tt) < 1e-3f;
            D.Rect(new Rect(xx, dope.y + (major ? 5 : 9), 1, major ? 10 : 6), Color.Hex((uint)(major ? 0x9A9A9A : 0x6A6A6A)));
            if (major) Gui.Label(new Rect(xx + 3, dope.y - 1, 34, 14), tt.ToString("0.##") + "s", Theme.TextDim, TextAlign.Left, 9);
        }
        // property rows in dope sheet
        float dopeScroll = 0;
        int rowsVisible = (int)((dope.height - 16) / rowH);
        int firstRow = Mathf.Clamp(app.AnimSelectedBinding - rowsVisible / 2, 0, Math.Max(0, clip.Bindings.Count - rowsVisible));
        var dopeInner = new Rect(dope.x + 1, dope.y + 16, dope.width - 2, dope.height - 17);
        Gui.PushClip(dopeInner);
        for (int vi = 0; vi < rowsVisible && firstRow + vi < clip.Bindings.Count; vi++)
        {
            int bi = firstRow + vi;
            var b = clip.Bindings[bi];
            float ry = dopeInner.y + vi * rowH;
            if ((vi & 1) == 1) D.Rect(new Rect(dopeInner.x, ry, dopeInner.width, rowH), new Color(1, 1, 1, 0.025f));
            if (bi == app.AnimSelectedBinding) D.Rect(new Rect(dopeInner.x, ry, dopeInner.width, rowH), Theme.Selection.WithAlpha(0.22f));
            // second grid lines
            for (float tt = 0; tt <= _cTimeMax + 1e-4f; tt += step * 2f)
                D.Rect(new Rect(t2x(tt), ry, 1, rowH), new Color(1, 1, 1, 0.045f));
            Color kc = AnimatedPropertyInfo.CurveColor(b.Property);
            for (int ki = 0; ki < b.Curve.Keys.Count; ki++)
            {
                var k = b.Curve.Keys[ki];
                Vector2 kp = new(t2x(k.Time), ry + rowH * 0.5f);
                bool selKey = bi == app.AnimSelectedBinding && ki == app.AnimSelectedKey;
                Diamond(kp, 4.6f, selKey ? Color.white : kc);
                if (selKey) Diamond(kp, 6.4f, new Color(0, 0, 0, 0)) ;
                if (selKey) { D.Line(kp + new Vector2(-6.5f, 0), kp + new Vector2(-4.5f, 0), 1f, Theme.Orange); D.Line(kp + new Vector2(4.5f, 0), kp + new Vector2(6.5f, 0), 1f, Theme.Orange); }
            }
        }
        Gui.PopClip();

        // ---- curve editor
        D.Rect(curve, Color.Hex(0x202020));
        D.Border(curve, Theme.Border, 2f);
        var selB = clip.Bindings.Count > 0 ? clip.Bindings[Mathf.Clamp(app.AnimSelectedBinding, 0, clip.Bindings.Count - 1)] : null;
        if (selB != null)
        {
            // value range
            float mn = float.MaxValue, mx = float.MinValue;
            foreach (var k in selB.Curve.Keys) { mn = MathF.Min(mn, k.Value); mx = MathF.Max(mx, k.Value); }
            for (int s = 0; s <= 64; s++) { float v = selB.Curve.Evaluate(len * s / 64f); mn = MathF.Min(mn, v); mx = MathF.Max(mx, v); }
            if (mn == float.MaxValue) { mn = 0; mx = 1; }
            float span = MathF.Max(0.2f, mx - mn); mn -= span * 0.15f; mx += span * 0.15f;
            _cValMin = mn; _cValMax = mx;
            float cpad = 6;
            float v2y(float v) => curve.yMax - cpad - (curve.height - cpad * 2) * ((v - _cValMin) / (_cValMax - _cValMin));
            var inner = new Rect(curve.x + 1, curve.y + 1, curve.width - 2, curve.height - 2);
            Gui.PushClip(inner);
            // horizontal grid
            for (int gl = 0; gl <= 4; gl++)
            {
                float gv = Mathf.Lerp(_cValMin, _cValMax, gl / 4f);
                float gy = v2y(gv);
                D.Rect(new Rect(inner.x, gy, inner.width, 1), new Color(1, 1, 1, gl == 0 || gl == 4 ? 0.09f : 0.05f));
                Gui.Label(new Rect(inner.x + 3, gy - 11, 60, 11), gv.ToString("0.##"), new Color(1, 1, 1, 0.35f), TextAlign.Left, 9);
            }
            // vertical grid
            for (float tt = 0; tt <= _cTimeMax + 1e-4f; tt += step * 2f)
                D.Rect(new Rect(t2x(tt), inner.y, 1, inner.height), new Color(1, 1, 1, 0.05f));
            // curve line
            Color ccol = AnimatedPropertyInfo.CurveColor(selB.Property);
            var pts = new List<Vector2>(96);
            for (int s = 0; s <= 96; s++) { float tt = len * s / 96f; pts.Add(new Vector2(t2x(tt), v2y(selB.Curve.Evaluate(tt)))); }
            // draw as connected AA segments
            for (int s = 0; s + 1 < pts.Count; s++) D.Line(pts[s], pts[s + 1], 2.0f, ccol);
            // keys + tangents
            for (int ki = 0; ki < selB.Curve.Keys.Count; ki++)
            {
                var k = selB.Curve.Keys[ki];
                Vector2 kp = new(t2x(k.Time), v2y(k.Value));
                bool selKey = ki == app.AnimSelectedKey;
                if (selKey)
                {
                    float hdt = 0.12f * len;
                    Vector2 hl = new(t2x(MathF.Max(0, k.Time - hdt)), v2y(k.Value - k.InTangent * MathF.Min(hdt, k.Time)));
                    Vector2 hr = new(t2x(MathF.Min(len, k.Time + hdt)), v2y(k.Value + k.OutTangent * MathF.Min(hdt, len - k.Time)));
                    D.Line(hl, hr, 1.2f, new Color(1, 1, 1, 0.35f));
                    D.Line(kp, hl, 1.2f, new Color(0.55f, 0.75f, 1f, 0.8f));
                    D.Line(kp, hr, 1.2f, new Color(0.55f, 0.75f, 1f, 0.8f));
                    D.Circle(hl, 2.6f, Color.Hex(0x8FC0FF)); D.Circle(hr, 2.6f, Color.Hex(0x8FC0FF));
                }
                D.Circle(kp, selKey ? 4.4f : 3.4f, selKey ? Color.white : ccol);
                D.Ring(kp, selKey ? 4.4f : 3.4f, new Color(0, 0, 0, 0.65f), 1.2f);
            }
            // playhead
            float px = t2x(app.AnimTime);
            D.Rect(new Rect(px - 0.75f, inner.y, 1.5f, inner.height), Color.Hex(0xE05050));
            // value readout
            string readout = $"t = {app.AnimTime:0.00}s     value = {selB.Curve.Evaluate(app.AnimTime):0.###}";
            Gui.Label(new Rect(inner.xMax - 190, inner.y + 3, 184, 14), readout, new Color(1, 1, 1, 0.62f), TextAlign.Right, 10);
            Gui.PopClip();

            // ---- curve area interaction: keys / scrub
            bool overCurve = Gui.HoverRaw(inner) && !Gui.PopupOpen;
            bool overDope = Gui.HoverRaw(dopeInner) && !Gui.PopupOpen;
            if (overDope && In.LeftPressed)
            {
                // find key under mouse in dope sheet
                int hitRow = firstRow + (int)((In.MousePos.y - dopeInner.y) / rowH);
                if (hitRow >= 0 && hitRow < clip.Bindings.Count)
                {
                    var hb = clip.Bindings[hitRow];
                    for (int ki = 0; ki < hb.Curve.Keys.Count; ki++)
                    {
                        if (MathF.Abs(t2x(hb.Curve.Keys[ki].Time) - In.MousePos.x) < 7f)
                        {
                            app.AnimSelectedBinding = hitRow; app.AnimSelectedKey = ki;
                            app.ResumeAnimPreview();
                            app.AnimDraggingKey = true; app.AnimDragBinding = hitRow; app.AnimDragKey = ki; app.AnimDragMode = 1;
                            app.AnimDragStartTime = hb.Curve.Keys[ki].Time; app.AnimDragStartValue = hb.Curve.Keys[ki].Value; app.AnimDragStartMouseX = In.MousePos.x; app.AnimDragStartMouseY = In.MousePos.y;
                            _cScrubbing = false;
                            goto doneDopeClick;
                        }
                    }
                }
                // else scrub
                _cScrubbing = true; app.AnimPlaying = false; app.ResumeAnimPreview();
                app.AnimTime = x2t(In.MousePos.x); app.SampleAnimation();
            doneDopeClick: ;
            }
            else if (overCurve && In.LeftPressed)
            {
                int hit = -1;
                for (int ki = 0; ki < selB.Curve.Keys.Count; ki++)
                {
                    var k = selB.Curve.Keys[ki];
                    Vector2 kp = new(t2x(k.Time), v2y(k.Value));
                    if (Vector2.Distance(kp, In.MousePos) < 8f) { hit = ki; break; }
                }
                if (hit >= 0)
                {
                    app.ResumeAnimPreview();
                    app.AnimSelectedKey = hit;
                    app.AnimDraggingKey = true; app.AnimDragBinding = app.AnimSelectedBinding; app.AnimDragKey = hit; app.AnimDragMode = 2;
                    app.AnimDragStartTime = selB.Curve.Keys[hit].Time; app.AnimDragStartValue = selB.Curve.Keys[hit].Value;
                    app.AnimDragStartMouseX = In.MousePos.x; app.AnimDragStartMouseY = In.MousePos.y;
                    _cScrubbing = false;
                }
                else { _cScrubbing = true; app.AnimPlaying = false; app.ResumeAnimPreview(); app.AnimTime = x2t(In.MousePos.x); app.SampleAnimation(); }
            }
            if (_cScrubbing)
            {
                if (In.LeftDown) { app.AnimTime = x2t(In.MousePos.x); app.SampleAnimation(); }
                else _cScrubbing = false;
            }
            if (app.AnimDraggingKey && In.LeftDown)
            {
                if (app.AnimDragBinding >= 0 && app.AnimDragBinding < clip.Bindings.Count)
                {
                    var db = clip.Bindings[app.AnimDragBinding];
                    if (app.AnimDragKey >= 0 && app.AnimDragKey < db.Curve.Keys.Count)
                    {
                        var k = db.Curve.Keys[app.AnimDragKey];
                        float dt = (In.MousePos.x - app.AnimDragStartMouseX) / (dope.width - padL - padR) * _cTimeMax;
                        k.Time = MathF.Round(Mathf.Clamp(app.AnimDragStartTime + dt, 0, len), 2);
                        if (app.AnimDragMode == 2)
                        {
                            float dv = -(In.MousePos.y - app.AnimDragStartMouseY) / (curve.height - cpad * 2) * (_cValMax - _cValMin);
                            k.Value = app.AnimDragStartValue + dv;
                        }
                        db.Curve.Keys[app.AnimDragKey] = k;
                        app.MarkAnimDirty();
                        app.AnimTime = k.Time; app.SampleAnimation();
                    }
                }
            }
            else if (app.AnimDraggingKey && !In.LeftDown)
            {
                app.AnimDraggingKey = false;
                if (app.AnimDragBinding >= 0 && app.AnimDragBinding < clip.Bindings.Count)
                {
                    var db = clip.Bindings[app.AnimDragBinding];
                    float selT = app.AnimDragKey >= 0 && app.AnimDragKey < db.Curve.Keys.Count ? db.Curve.Keys[app.AnimDragKey].Time : 0;
                    db.Curve.Sort();
                    int newIdx = db.Curve.Keys.FindIndex(k => MathF.Abs(k.Time - selT) < 1e-4f);
                    app.AnimSelectedKey = newIdx >= 0 ? newIdx : -1;
                    app.AnimSelectedBinding = app.AnimDragBinding;
                }
            }
            // playhead in dope sheet
            D.Rect(new Rect(px - 0.75f, dope.y + 1, 1.5f, dope.height - 2), Color.Hex(0xE05050));
            D.Triangle(new Vector2(px - 4, dope.y + 1), new Vector2(px + 4, dope.y + 1), new Vector2(px, dope.y + 7), Color.Hex(0xE05050));
        }
    }

    static readonly Color[] SkeletalChannelColors = { Color.Hex(0xE0605A), Color.Hex(0x6FCF6F), Color.Hex(0x5B9BD5), Color.Hex(0xE8C45A) };

    static Color TrackColor(SkeletonTrack t) => t.Target == SkeletonTrackTarget.Rotation ? Color.Hex(0xE0A030) : t.Target == SkeletonTrackTarget.Scale ? Color.Hex(0xB07AD8) : Color.Hex(0x5B9BD5);

    static void TrackSample(SkeletonTrack t, float time, float[] ch)
    {
        if (t.Target == SkeletonTrackTarget.Rotation) { var q = t.EvaluateRotation(time); ch[0] = q.x; ch[1] = q.y; ch[2] = q.z; ch[3] = q.w; }
        else { var v = t.EvaluateVector(time); ch[0] = v.x; ch[1] = v.y; ch[2] = v.z; }
    }

    /// <summary>Dope sheet + curve view for imported skeletal clips: bone tracks with key markers, scrubbable timeline and per-channel curves (read-only).</summary>
    static void DrawSkeletalClipBody(EditorApp app, Rect body, AnimationClipData clip)
    {
        int ntracks = clip.SkeletonTracks.Count;
        if (ntracks == 0) return;
        float len = MathF.Max(0.01f, clip.Length);
        if (app.AnimSelectedBinding < 0 || app.AnimSelectedBinding >= ntracks) app.AnimSelectedBinding = 0;
        float propsW = 142;
        var propsR = new Rect(body.x, body.y, propsW, body.height);
        D.Rect(propsR, Color.Hex(0x272727));
        D.Rect(new Rect(propsR.xMax - 1, propsR.y, 1, propsR.height), Theme.Border);
        float rowH = 22f;
        float pscroll = Gui.BeginScroll("anim-props", propsR, ntracks * rowH + 24);
        for (int i = 0; i < ntracks; i++)
        {
            var tr = clip.SkeletonTracks[i];
            var row = new Rect(propsR.x + 1, propsR.y + 3 + i * rowH - pscroll, propsR.width - 2, rowH - 2);
            bool sel = app.AnimSelectedBinding == i;
            bool hover = Gui.Hover(row);
            if (sel) D.Rect(row, Theme.Selection, 2f);
            else if (hover) D.Rect(row, new Color(1, 1, 1, 0.06f), 2f);
            string leaf = tr.Path.Contains('/') ? tr.Path.Substring(tr.Path.LastIndexOf('/') + 1) : tr.Path;
            string tname = tr.Target == SkeletonTrackTarget.Rotation ? "rotation" : tr.Target == SkeletonTrackTarget.Scale ? "scale" : "position";
            Color col = TrackColor(tr);
            Gui.Label(new Rect(row.x + 6, row.y, row.width - 8, 12), leaf + " · " + tname, sel ? Theme.SelectionText : col, TextAlign.Left, 10);
            int slash = tr.Path.LastIndexOf('/');
            string parent = slash > 0 ? tr.Path.Substring(0, slash) : "(root)";
            Gui.LabelClipped(new Rect(row.x + 6, row.y + 10, row.width - 8, 11), parent, Theme.TextDim, TextAlign.Left, 9);
            if (hover && In.LeftPressed) { Gui.Pressed(row); app.AnimSelectedBinding = i; app.AnimSelectedKey = -1; }
        }
        {
            var info = new Rect(propsR.x + 6, propsR.y + 3 + ntracks * rowH - pscroll, propsR.width - 12, 16);
            Gui.LabelClipped(info, "Imported skeletal clip · read-only", Theme.TextDisabled, TextAlign.Left, 9);
        }
        Gui.EndScroll("anim-props", propsR);

        float tlX = propsR.xMax + 6, tlW = body.xMax - tlX - 6;
        float bodyH = body.height;
        float dopeH = MathF.Max(70, bodyH * 0.42f);
        var dope = new Rect(tlX, body.y + 4, tlW, dopeH);
        var curve = new Rect(tlX, dope.yMax + 8, tlW, body.yMax - dope.yMax - 12);
        float padL = 4, padR = 8;
        float t2x(float time) => dope.x + padL + (dope.width - padL - padR) * (time / _cTimeMax);
        float x2t(float x) => Mathf.Clamp(((x - dope.x - padL) / (dope.width - padL - padR)) * _cTimeMax, 0, _cTimeMax);
        _cTimeMax = MathF.Max(len * 1.02f, 0.1f);

        // ---- dope sheet
        D.Rect(dope, Color.Hex(0x242424));
        D.Border(dope, Theme.Border, 2f);
        D.Rect(new Rect(dope.x + 1, dope.y + 1, dope.width - 2, 14), Color.Hex(0x2E2E2E));
        float step = len <= 1.2f ? 0.1f : len <= 3f ? 0.25f : len <= 6f ? 0.5f : len <= 15f ? 1f : 2f;
        for (float tt = 0; tt <= _cTimeMax + 1e-4f; tt += step)
        {
            float xx = t2x(tt);
            bool major = MathF.Abs(MathF.Round(tt / (step * 2f)) * step * 2f - tt) < 1e-3f;
            D.Rect(new Rect(xx, dope.y + (major ? 5 : 9), 1, major ? 10 : 6), Color.Hex((uint)(major ? 0x9A9A9A : 0x6A6A6A)));
            if (major) Gui.Label(new Rect(xx + 3, dope.y - 1, 38, 14), tt.ToString("0.##") + "s", Theme.TextDim, TextAlign.Left, 9);
        }
        int rowsVisible = Math.Max(1, (int)((dope.height - 16) / rowH));
        int firstRow = Mathf.Clamp(app.AnimSelectedBinding - rowsVisible / 2, 0, Math.Max(0, ntracks - rowsVisible));
        var dopeInner = new Rect(dope.x + 1, dope.y + 16, dope.width - 2, dope.height - 17);
        Gui.PushClip(dopeInner);
        for (int vi = 0; vi < rowsVisible && firstRow + vi < ntracks; vi++)
        {
            int bi = firstRow + vi;
            var tr = clip.SkeletonTracks[bi];
            float ry = dopeInner.y + vi * rowH;
            if ((vi & 1) == 1) D.Rect(new Rect(dopeInner.x, ry, dopeInner.width, rowH), new Color(1, 1, 1, 0.025f));
            if (bi == app.AnimSelectedBinding) D.Rect(new Rect(dopeInner.x, ry, dopeInner.width, rowH), Theme.Selection.WithAlpha(0.22f));
            for (float tt = 0; tt <= _cTimeMax + 1e-4f; tt += step * 2f)
                D.Rect(new Rect(t2x(tt), ry, 1, rowH), new Color(1, 1, 1, 0.045f));
            Color kc = TrackColor(tr);
            for (int ki = 0; ki < tr.KeyCount; ki++)
            {
                Vector2 kp = new(t2x(tr.Times[ki]), ry + rowH * 0.5f);
                bool selKey = bi == app.AnimSelectedBinding && ki == app.AnimSelectedKey;
                Diamond(kp, 4.2f, selKey ? Color.white : kc);
                if (selKey) { D.Line(kp + new Vector2(-6.5f, 0), kp + new Vector2(-4.5f, 0), 1f, Theme.Orange); D.Line(kp + new Vector2(4.5f, 0), kp + new Vector2(6.5f, 0), 1f, Theme.Orange); }
            }
        }
        Gui.PopClip();

        // ---- curve editor for the selected bone track
        D.Rect(curve, Color.Hex(0x202020));
        D.Border(curve, Theme.Border, 2f);
        var selT = clip.SkeletonTracks[Mathf.Clamp(app.AnimSelectedBinding, 0, ntracks - 1)];
        int nch = selT.Target == SkeletonTrackTarget.Rotation ? 4 : 3;
        float[] ch = new float[4];
        float mn = float.MaxValue, mx = float.MinValue;
        const int samples = 96;
        var sampleVals = new float[(samples + 1) * 4];
        for (int s = 0; s <= samples; s++)
        {
            TrackSample(selT, len * s / samples, ch);
            for (int c = 0; c < nch; c++) { float v = ch[c]; sampleVals[s * 4 + c] = v; if (v < mn) mn = v; if (v > mx) mx = v; }
        }
        if (mn == float.MaxValue) { mn = 0; mx = 1; }
        float span = MathF.Max(0.2f, mx - mn); mn -= span * 0.15f; mx += span * 0.15f;
        float cpad = 6;
        float v2y(float v) => curve.yMax - cpad - (curve.height - cpad * 2) * ((v - mn) / (mx - mn));
        var inner = new Rect(curve.x + 1, curve.y + 1, curve.width - 2, curve.height - 2);
        Gui.PushClip(inner);
        for (int gl = 0; gl <= 4; gl++)
        {
            float gv = Mathf.Lerp(mn, mx, gl / 4f);
            float gy = v2y(gv);
            D.Rect(new Rect(inner.x, gy, inner.width, 1), new Color(1, 1, 1, gl == 0 || gl == 4 ? 0.09f : 0.05f));
            Gui.Label(new Rect(inner.x + 3, gy - 11, 62, 11), gv.ToString("0.##"), new Color(1, 1, 1, 0.35f), TextAlign.Left, 9);
        }
        for (float tt = 0; tt <= _cTimeMax + 1e-4f; tt += step * 2f)
            D.Rect(new Rect(t2x(tt), inner.y, 1, inner.height), new Color(1, 1, 1, 0.05f));
        for (int c = 0; c < nch; c++)
        {
            Color cc = SkeletalChannelColors[c];
            Vector2 prev = new(t2x(0), v2y(sampleVals[c]));
            for (int s = 1; s <= samples; s++)
            {
                Vector2 cur = new(t2x(len * s / samples), v2y(sampleVals[s * 4 + c]));
                D.Line(prev, cur, 2.0f, cc);
                prev = cur;
            }
        }
        float px = t2x(app.AnimTime);
        D.Rect(new Rect(px - 0.75f, inner.y, 1.5f, inner.height), Color.Hex(0xE05050));
        TrackSample(selT, app.AnimTime, ch);
        string tname2 = selT.Target == SkeletonTrackTarget.Rotation ? "quat" : selT.Target == SkeletonTrackTarget.Scale ? "scale" : "pos";
        string readout = selT.Target == SkeletonTrackTarget.Rotation
            ? string.Create(CultureInfo.InvariantCulture, $"t={app.AnimTime:0.00}s  {tname2} ({ch[0]:0.###}, {ch[1]:0.###}, {ch[2]:0.###}, {ch[3]:0.###})")
            : string.Create(CultureInfo.InvariantCulture, $"t={app.AnimTime:0.00}s  {tname2} ({ch[0]:0.###}, {ch[1]:0.###}, {ch[2]:0.###})");
        Gui.Label(new Rect(inner.xMax - 250, inner.y + 3, 244, 14), readout, new Color(1, 1, 1, 0.62f), TextAlign.Right, 10);
        // channel legend
        string[] chNames = selT.Target == SkeletonTrackTarget.Rotation ? new[] { "x", "y", "z", "w" } : new[] { "x", "y", "z" };
        float lx = inner.x + 6;
        for (int c = 0; c < nch; c++)
        {
            D.Rect(new Rect(lx, inner.y + 6, 8, 3), SkeletalChannelColors[c], 1f);
            Gui.Label(new Rect(lx + 11, inner.y + 1, 16, 12), chNames[c], SkeletalChannelColors[c], TextAlign.Left, 9);
            lx += 30;
        }
        Gui.PopClip();

        // ---- timeline interaction: scrub + select track/key (read-only, keys cannot be dragged)
        bool overDope = Gui.HoverRaw(dopeInner) && !Gui.PopupOpen;
        if (overDope && In.LeftPressed)
        {
            _cScrubbing = false;
            int hitRow = firstRow + (int)((In.MousePos.y - dopeInner.y) / rowH);
            if (hitRow >= 0 && hitRow < ntracks)
            {
                app.AnimSelectedBinding = hitRow;
                app.AnimSelectedKey = -1;
                var hb = clip.SkeletonTracks[hitRow];
                for (int ki = 0; ki < hb.KeyCount; ki++)
                    if (MathF.Abs(t2x(hb.Times[ki]) - In.MousePos.x) < 7f) { app.AnimSelectedKey = ki; break; }
            }
            _cScrubbing = true; app.AnimPlaying = false; app.ResumeAnimPreview();
            app.AnimTime = x2t(In.MousePos.x); app.SampleAnimation();
        }
        if (_cScrubbing)
        {
            if (In.LeftDown) { app.AnimTime = x2t(In.MousePos.x); app.SampleAnimation(); }
            else _cScrubbing = false;
        }
        // playhead in dope sheet
        D.Rect(new Rect(px - 0.75f, dope.y + 1, 1.5f, dope.height - 2), Color.Hex(0xE05050));
        D.Triangle(new Vector2(px - 4, dope.y + 1), new Vector2(px + 4, dope.y + 1), new Vector2(px, dope.y + 7), Color.Hex(0xE05050));
    }

    static void Diamond(Vector2 c, float r, Color col)
    {
        D.Triangle(new Vector2(c.x, c.y - r), new Vector2(c.x + r, c.y), new Vector2(c.x, c.y + r), col);
        D.Triangle(new Vector2(c.x, c.y - r), new Vector2(c.x - r, c.y), new Vector2(c.x, c.y + r), col);
    }
}
