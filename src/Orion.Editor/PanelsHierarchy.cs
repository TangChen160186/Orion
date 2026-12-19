using Orion.Assets;
using Orion.UI;

namespace Orion.Editor;

/// <summary>
/// Unity-style Hierarchy panel: scene header, tree rows with per-type flat glyphs, single / ctrl / shift multi-selection,
/// inline rename (F2), expand &amp; collapse (Alt+click = recursive), drag &amp; drop reorder &amp; reparent with drop indicators,
/// live search filter (name substrings, t:type, tag:, layer:, -negation), right-click context menus, active toggle,
/// keyboard navigation (Up/Down/Left/Right/Home/End/Ctrl+A) and scroll-into-view.
/// </summary>
public static partial class Panels
{
    const float HierRowH = 20f, HierHeaderH = 22f;
    const string HierSearchId = "hier-search"; // must match the inline editor id used for rename ("hier-rename" is separate)

    sealed class HierRow
    {
        public GameObject Go;
        public int Depth;
        public bool Matched, Dimmed, HasChildren, Collapsed;
        public float Y;
    }

    struct HierMenuItem
    {
        public string label, shortcut;
        public Action action;
        public bool enabled, sep, header;
    }

    static HierMenuItem HItem(string label, Action action, string shortcut = null, bool enabled = true) => new() { label = label, action = action, shortcut = shortcut, enabled = enabled };
    static HierMenuItem HSep() => new() { sep = true };
    static HierMenuItem HHead(string label) => new() { label = label, header = true };

    static readonly List<HierRow> _hierRows = new();
    static readonly Dictionary<GameObject, Rect> _rowRectsCache = new();
    static readonly Dictionary<GameObject, Rect> _foldoutRectsCache = new();
    static readonly Dictionary<string, Rect> _ctxItemRects = new();
    static Rect _hierSceneHeaderRect, _hierSceneFoldoutRect, _hierSearchFieldRect, _hierSearchClearRect, _hierContentRect;
    static int _hierExpandFrames; static GameObject _hierExpandTarget;
    static int _hierLastPrimaryId = -1;
    static Vector2 _hierPressMouse;
    static readonly List<GameObject> _hierDragList = new();

    // ---- geometry accessors (used by the automated hierarchy regression test)
    public static bool TryGetRowRect(GameObject go, out Rect rect) => _rowRectsCache.TryGetValue(go, out rect);
    public static bool TryGetRowFoldoutRect(GameObject go, out Rect rect) => _foldoutRectsCache.TryGetValue(go, out rect);
    public static bool TryGetContextItemRect(string label, out Rect rect) => _ctxItemRects.TryGetValue(label, out rect);
    public static Rect ActiveToggleRect(Rect row) => new(row.xMax - 26, row.y + 3, 14, 14);
    public static bool TryGetSceneHeaderRects(out Rect header, out Rect foldout) { header = _hierSceneHeaderRect; foldout = _hierSceneFoldoutRect; return header.width > 1; }
    public static bool TryGetSearchFieldRects(out Rect field, out Rect clear) { field = _hierSearchFieldRect; clear = _hierSearchClearRect; return field.width > 1; }
    public static Rect HierarchyContentRect => _hierContentRect;
    public static bool IsHierarchySearchEditing => Gui.IsEditing && Gui.EditingId == HierSearchId;

    // ================================================================== search filter
    sealed class HierFilter
    {
        readonly List<(string kind, string value, bool neg)> _tokens = new();
        public bool Active { get; }
        public string HighlightNeedle { get; }

        public HierFilter(string query)
        {
            string q = query ?? "";
            Active = !string.IsNullOrWhiteSpace(q);
            string needle = null;
            foreach (var raw in q.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string tok = raw.Trim(); bool neg = false;
                if (tok.StartsWith("-") && tok.Length > 1) { neg = true; tok = tok[1..]; }
                int ci = tok.IndexOf(':');
                if (ci > 0) _tokens.Add((tok[..ci].ToLowerInvariant(), tok[(ci + 1)..].ToLowerInvariant(), neg));
                else { _tokens.Add(("name", tok.ToLowerInvariant(), neg)); if (!neg && needle == null) needle = tok; }
            }
            HighlightNeedle = needle;
        }

        public bool Matches(GameObject go)
        {
            for (int i = 0; i < _tokens.Count; i++)
            {
                var (kind, value, neg) = _tokens[i];
                bool m = MatchToken(go, kind, value);
                if (neg) m = !m;
                if (!m) return false;
            }
            return true;
        }

        static bool MatchToken(GameObject go, string kind, string v)
        {
            switch (kind)
            {
                case "t":
                    if (v == "empty") return go.Components.Count <= 1;
                    for (int i = 0; i < go.Components.Count; i++)
                    {
                        string tn = go.Components[i].GetType().Name.ToLowerInvariant();
                        if (tn.Contains(v)) return true;
                    }
                    return false;
                case "tag": return (go.Tag ?? "").ToLowerInvariant().Contains(v);
                case "layer": return go.Layer.ToString() == v || LayerName(go.Layer).ToLowerInvariant().Contains(v);
                default: return go.Name.ToLowerInvariant().Contains(v);
            }
        }

        public static string LayerName(int layer) => layer switch { 0 => "Default", 1 => "TransparentFX", 2 => "Ignore Raycast", 4 => "Water", 5 => "UI", _ => "Layer " + layer };
    }

    static void BuildHierRows(EditorApp app, HierFilter filter)
    {
        _hierRows.Clear();
        if (app.Scene == null) return;
        if (filter.Active)
        {
            // show every matching object plus its ancestor chain; matching nodes are force-expanded so all hits are visible
            var matched = new HashSet<GameObject>();
            var keep = new HashSet<GameObject>();
            bool Visit(GameObject go)
            {
                bool any = filter.Matches(go);
                if (any) matched.Add(go);
                foreach (var ch in go.Transform.Children) any |= Visit(ch.GameObject);
                if (any) keep.Add(go);
                return any;
            }
            foreach (var r in app.Scene.Roots) Visit(r);
            void Walk(GameObject go, int depth)
            {
                if (!keep.Contains(go)) return;
                bool hasKids = false;
                foreach (var ch in go.Transform.Children) if (keep.Contains(ch.GameObject)) { hasKids = true; break; }
                _hierRows.Add(new HierRow { Go = go, Depth = depth, Matched = matched.Contains(go), Dimmed = !go.ActiveInHierarchy, HasChildren = hasKids, Collapsed = false });
                foreach (var ch in go.Transform.Children) Walk(ch.GameObject, depth + 1);
            }
            foreach (var r in app.Scene.Roots) Walk(r, 0);
        }
        else
        {
            if (app.SceneCollapsed) return;
            void Walk(GameObject go, int depth)
            {
                bool collapsed = app.Collapsed.Contains(go.InstanceId);
                _hierRows.Add(new HierRow { Go = go, Depth = depth, Dimmed = !go.ActiveInHierarchy, HasChildren = go.Transform.ChildCount > 0, Collapsed = collapsed });
                if (collapsed) return;
                foreach (var ch in go.Transform.Children) Walk(ch.GameObject, depth + 1);
            }
            foreach (var r in app.Scene.Roots) Walk(r, 0);
        }
    }

    // ================================================================== panel
    public static void DrawHierarchy(EditorApp app, Rect r)
    {
        PanelFrame(r, Theme.BgPanel);
        if (app.Scene == null) return;

        // ---------------------------------------------------------------- toolbar: [+] create menu + live search box (Unity style)
        var bar = new Rect(r.x + 1, r.y + 1, r.width - 2, 24);
        D.Rect(bar, Color.Hex(0x333333));
        D.Rect(new Rect(bar.x, bar.yMax - 1, bar.width, 1), Theme.Border);

        var plusR = new Rect(bar.x + 3, bar.y + 3, 22, 18);
        bool plusHover = Gui.Hover(plusR);
        if (plusHover) D.Rect(plusR, new Color(1, 1, 1, 0.10f), 2f);
        Icons.Plus(new Rect(plusR.x + 5, plusR.y + 3, 12, 12), plusHover ? Theme.TextBright : Theme.Text);
        if (plusHover && In.LeftPressed)
        {
            Gui.Pressed(plusR);
            OpenCreateMenu(app, new Vector2(plusR.x, plusR.yMax + 8));
        }

        var field = new Rect(plusR.xMax + 4, bar.y + 3, Math.Max(40f, bar.xMax - (plusR.xMax + 4) - 4), 18);
        _hierSearchFieldRect = field;
        bool searchEditing = Gui.IsEditing && Gui.EditingId == HierSearchId;
        Gui.Box(field, Color.Hex(0x1E1E1E), searchEditing ? Gui.ColAccent : Theme.Border, 2f);
        Icons.Search(new Rect(field.x + 4, field.y + 2, 13, 13), searchEditing ? Theme.Text : Theme.TextDim);
        // reserve room for the clear button while editing (and while text is committed) so the field width never shifts
        float clearW = (searchEditing || !string.IsNullOrEmpty(app.HierarchySearch)) ? 18 : 0;
        string buf = app.HierarchySearch ?? "";
        if (Gui.TextFieldInner(new Rect(field.x + 20, field.y + 1, field.width - 20 - clearW - 2, field.height - 2), ref buf, "All", HierSearchId))
            app.HierarchySearch = buf;
        // read the live editor text *after* TextFieldInner processed typed input so filtering updates on the same frame
        searchEditing = Gui.IsEditing && Gui.EditingId == HierSearchId;
        string effectiveSearch = searchEditing ? Gui.EditingText : (app.HierarchySearch ?? "");
        bool hasSearchText = effectiveSearch.Length > 0;
        if (hasSearchText)
        {
            var clr = new Rect(field.xMax - 19, field.y + 2, 14, 14);
            _hierSearchClearRect = clr;
            bool ch = Gui.Hover(clr);
            if (ch) D.Rect(clr, new Color(1, 1, 1, 0.14f), 7f);
            Icons.Close(new Rect(clr.x + 3.5f, clr.y + 3.5f, 7, 7), ch ? Theme.TextBright : Theme.TextDim);
            if (ch && In.LeftPressed) { Gui.Pressed(clr); app.HierarchySearch = ""; app.HierarchyRevealPending = true; }
        }
        else _hierSearchClearRect = default;

        // ---------------------------------------------------------------- build visible rows
        var filter = new HierFilter(effectiveSearch);
        BuildHierRows(app, filter);
        app.VisibleHierarchy.Clear();
        for (int i = 0; i < _hierRows.Count; i++) app.VisibleHierarchy.Add(_hierRows[i].Go);

        var content = new Rect(r.x + 1, bar.yMax, r.width - 2, Math.Max(10f, r.height - 25f));
        _hierContentRect = content;
        float contentH = HierHeaderH + _hierRows.Count * HierRowH + 32f;
        float scrollY = Gui.BeginScroll("hierarchy", content, contentH);

        // scroll the primary selection / rename target into view when requested (selection changed, F2, keyboard nav)
        int revealIdx = -1;
        if (app.RenamingObject != null) revealIdx = _hierRows.FindIndex(x => x.Go == app.RenamingObject);
        else if (app.SelectedObject != null) revealIdx = _hierRows.FindIndex(x => x.Go == app.SelectedObject);
        int primaryId = app.SelectedObject != null ? app.SelectedObject.InstanceId : -1;
        if ((app.HierarchyRevealPending || (primaryId != _hierLastPrimaryId && primaryId != -1)) && revealIdx >= 0)
        {
            float top = HierHeaderH + revealIdx * HierRowH, bottom = top + HierRowH;
            float sy = Gui.GetScroll("hierarchy").Y;
            if (top - 2f < sy) Gui.SetScrollY("hierarchy", top - 2f);
            else if (bottom + 2f > sy + content.height) Gui.SetScrollY("hierarchy", bottom + 2f - content.height);
            scrollY = Gui.GetScroll("hierarchy").Y;
        }
        app.HierarchyRevealPending = false;
        _hierLastPrimaryId = primaryId;

        _rowRectsCache.Clear();
        _foldoutRectsCache.Clear();
        float originY = content.y - scrollY;
        bool overScrollbar = In.MousePos.x >= content.xMax - 14f;
        bool popupOpen = Gui.PopupOpen;

        // ---------------------------------------------------------------- scene header row
        var header = new Rect(content.x, originY, content.width, HierHeaderH);
        _hierSceneHeaderRect = header;
        bool headerOnScreen = header.yMax > content.y - 1 && header.y < content.yMax + 1;
        _hierSceneFoldoutRect = new Rect(header.x + 5, header.y + 4, 14, 14);
        if (headerOnScreen)
        {
            bool headerHover = Gui.Hover(header) && !app.HierDragActive && !overScrollbar;
            var fo = _hierSceneFoldoutRect;
            if (headerHover) D.Rect(new Rect(header.x + 1, header.y, header.width - 2, header.height), new Color(1, 1, 1, 0.05f), 2f);
            bool foHover = headerHover && fo.Contains(In.MousePos);
            if (foHover) D.Rect(fo, new Color(1, 1, 1, 0.12f), 2f);
            Icons.Foldout(new Vector2(fo.center.x, fo.center.y), !app.SceneCollapsed || filter.Active, foHover ? Theme.TextBright : Theme.TextDim);
            Icons.SceneGlyph(new Rect(header.x + 23, header.y + 3, 16, 16), Color.Hex(0x9DB6D8));
            string sname = app.Scene.Name ?? "Scene";
            float nameW = header.width - 46 - (header.width > 210 ? 58 : 8);
            Gui.LabelClipped(new Rect(header.x + 44, header.y, Math.Max(20f, nameW), header.height), sname, Theme.TextBright, TextAlign.Left, 12);
            if (header.width > 210)
                Gui.Label(new Rect(header.xMax - 66, header.y, 58, header.height), $"{_hierRows.Count} obj", Theme.TextDisabled, TextAlign.Right, 10);

            if (headerHover && !popupOpen)
            {
                if (In.RightPressed)
                {
                    OpenSceneContextMenu(app, In.MousePos);
                }
                else if (In.LeftPressed)
                {
                    if (fo.Contains(In.MousePos) || In.DoubleClick) app.SceneCollapsed = !app.SceneCollapsed;
                    Gui.Pressed(header);
                }
            }
        }

        // ---------------------------------------------------------------- object rows
        for (int i = 0; i < _hierRows.Count; i++)
        {
            var hr = _hierRows[i];
            var go = hr.Go;
            hr.Y = HierHeaderH + i * HierRowH;
            var row = new Rect(content.x, originY + hr.Y, content.width, HierRowH);
            if (row.yMax < content.y - 1 || row.y > content.yMax + 1) continue;
            _rowRectsCache[go] = row;

            bool selected = app.Selection.Contains(go);
            bool primary = app.SelectedObject == go;
            bool renaming = app.RenamingObject == go;
            bool rowHover = Gui.Hover(row) && !app.HierDragActive && !overScrollbar;
            bool rowHoverDraw = rowHover || (Gui.HoverRaw(row) && !app.HierDragActive && !overScrollbar);

            // ---- row background
            var bg = new Rect(row.x + 1, row.y, row.width - 2, row.height);
            if (selected) D.Rect(bg, primary ? Gui.ColSelection : Color.Lerp(Theme.Selection, Theme.BgPanel, 0.32f), 2f);
            else if (rowHoverDraw) D.Rect(bg, new Color(1, 1, 1, 0.06f), 2f);
            if (selected && primary) D.Rect(new Rect(bg.x, bg.y + 2, 2, bg.height - 4), Color.Hex(0x7FB8F5), 1f);

            // ---- foldout
            float ix = row.x + 8 + hr.Depth * 14;
            var fo = new Rect(ix, row.y + 3, 14, 14);
            if (hr.HasChildren) _foldoutRectsCache[go] = fo;
            if (hr.HasChildren)
            {
                bool foHot = rowHover && !filter.Active && fo.Contains(In.MousePos);
                if (foHot) D.Rect(fo, new Color(1, 1, 1, 0.14f), 2f);
                Icons.Foldout(new Vector2(fo.center.x, fo.center.y), !hr.Collapsed, selected ? Color.Hex(0xE8EEF8) : (foHot ? Theme.TextBright : Theme.TextDim));
            }

            // ---- icon (flat glyph chosen by component / mesh shape)
            var iconR = new Rect(ix + 15, row.y + 2, 16, 16);
            Color baseCol = selected ? Color.Hex(0xECF3FF) : (hr.Dimmed ? Color.Hex(0x5C6673) : Color.Hex(0x93A9C6));
            var lightC = go.GetComponent<Light>();
            var camC = go.GetComponent<Camera>();
            var mf = go.GetComponent<MeshFilter>();
            var mesh = mf != null ? AssetDatabase.LoadMesh(mf.MeshGuid) : null;
            var smrIcon = mesh == null ? go.GetComponent<SkinnedMeshRenderer>() : null;
            if (smrIcon != null) mesh = AssetDatabase.LoadModel(smrIcon.ModelGuid)?.Mesh;
            if (lightC != null) Icons.LightFlat(iconR, selected ? Theme.Yellow : (hr.Dimmed ? Color.Hex(0x76683C) : Color.Hex(0xD8B95A)));
            else if (camC != null) Icons.CameraFlat(iconR, selected ? Color.white : (hr.Dimmed ? Color.Hex(0x66707E) : Color.Hex(0x9DB6D8)));
            else if (mesh != null) Icons.MeshGlyph(smrIcon != null ? "Model" : mesh.Name, iconR, baseCol);
            else if (go.Transform.ChildCount > 0) Icons.EmptyGlyph(iconR, baseCol, true);
            else Icons.EmptyGlyph(iconR, baseCol, false);

            // ---- name (inline rename field / search highlight / plain label)
            float nx = ix + 34;
            float textMaxW = Math.Max(16f, row.xMax - nx - 26f);
            if (renaming)
            {
                var ren = new Rect(nx - 3, row.y + 1, Math.Min(240f, row.xMax - nx - 26f), HierRowH - 2);
                Gui.TextField(ren, ref app.RenameText, "", "hier-rename");
                if (!Gui.IsEditing) app.CommitRename();
            }
            else
            {
                Color nameCol = selected ? Theme.SelectionText : (hr.Dimmed ? Color.Hex(0x727C89) : Theme.Text);
                if (filter.Active && hr.Matched && !string.IsNullOrEmpty(filter.HighlightNeedle))
                    DrawHighlightedName(go.Name, nx, row, textMaxW, nameCol, selected ? Color.Hex(0xFFE9A8) : Theme.HighlightText, filter.HighlightNeedle);
                else
                    Gui.LabelClipped(new Rect(nx - 2, row.y, textMaxW, row.height), go.Name, nameCol, TextAlign.Left, 12);
            }

            // ---- active toggle checkbox (right side; always shown for inactive objects, on hover/selection for active ones)
            var tg = ActiveToggleRect(row);
            bool showToggle = !go.ActiveSelf || rowHover || selected;
            if (showToggle && !renaming)
            {
                var box = new Rect(tg.x + 1, tg.y + 1, 12, 12);
                bool tgHover = rowHover && tg.Contains(In.MousePos);
                if (go.ActiveSelf)
                {
                    D.Rect(box, tgHover ? Color.Hex(0x4A8AD4) : Color.Hex(0x3A76BE), 2.5f);
                    D.Line(new Vector2(box.x + 2.6f, box.y + 6.2f), new Vector2(box.x + 5.2f, box.y + 9f), 1.6f, Color.white);
                    D.Line(new Vector2(box.x + 5.2f, box.y + 9f), new Vector2(box.x + 9.6f, box.y + 3.2f), 1.6f, Color.white);
                }
                else
                {
                    D.Rect(box, new Color(0.10f, 0.10f, 0.11f, 0.6f), 2.5f);
                    D.Border(box, tgHover ? Color.Hex(0x9AA0A8) : Color.Hex(0x5A5F66), 2.5f, 1.2f);
                }
            }

            // ---- row input
            if (rowHover && !popupOpen)
            {
                // while a search filter is active every row is force-expanded, so the foldout does not toggle the underlying tree
                bool foHit = hr.HasChildren && !filter.Active && fo.Contains(In.MousePos);
                bool tgHit = showToggle && !renaming && tg.Contains(In.MousePos);
                if (In.RightPressed)
                {
                    if (!selected) app.Select(go);
                    OpenObjectContextMenu(app, go, In.MousePos);
                }
                else if (In.LeftPressed)
                {
                    if (foHit)
                    {
                        if (In.Alt) app.ToggleCollapsedRecursive(go); else app.ToggleCollapsed(go);
                        app.HierDragCand = null;
                    }
                    else if (tgHit)
                    {
                        app.ToggleActive(go);
                        app.HierDragCand = null;
                    }
                    else
                    {
                        if (In.Ctrl) { app.ToggleSelection(go); app.HierDragCand = null; }
                        else if (In.Shift) { app.SelectRangeTo(go); app.HierDragCand = null; }
                        else { app.Select(go); app.HierDragCand = app.Playing ? null : go; _hierPressMouse = In.MousePos; }
                        if (In.DoubleClick)
                        {
                            app.HierDragCand = null;
                            if (hr.HasChildren) app.ToggleCollapsed(go); else app.FrameSelected();
                        }
                    }
                    Gui.Pressed(row);
                }
            }
        }

        if (filter.Active && _hierRows.Count == 0)
            Gui.Label(new Rect(content.x, content.y + 34, content.width, 20), "No objects match the search", Theme.TextDim, TextAlign.Center, 11);

        // ---------------------------------------------------------------- keyboard navigation (while the pointer is over the tree)
        if (!Gui.IsEditing && !popupOpen && app.HierDragGo == null && !overScrollbar && content.Contains(In.MousePos))
        {
            if (In.Ctrl && In.KeyPressed(UIKey.A)) app.SelectAll();
            else if (In.KeyPressed(UIKey.Down)) app.HierMoveSelection(1);
            else if (In.KeyPressed(UIKey.Up)) app.HierMoveSelection(-1);
            else if (In.KeyPressed(UIKey.Home)) app.HierSelectEdge(false);
            else if (In.KeyPressed(UIKey.End)) app.HierSelectEdge(true);
            else if (In.KeyPressed(UIKey.Right)) app.HierExpandOrChild();
            else if (In.KeyPressed(UIKey.Left)) app.HierCollapseOrParent();
        }

        // ---------------------------------------------------------------- drag & drop (arm, compute drop target, indicators, drop)
        UpdateHierarchyDrag(app, content, originY);

        Gui.EndScroll("hierarchy", content);

        // floating badge that follows the cursor while dragging a row
        if (app.HierDragActive && app.HierDragGo != null && _hierDragList.Count > 0)
        {
            var prevClip = D.Clip;
            D.SetClip(UIDrawList.InfiniteClip);
            string txt = _hierDragList.Count == 1 ? _hierDragList[0].Name : $"{_hierDragList.Count} objects";
            float tw = Gui.TextWidth(txt, 11);
            var br = new Rect(In.MousePos.x + 14, In.MousePos.y + 12, tw + 46, 23);
            D.Shadow(br, 4, 6, new Color(0, 0, 0, 0.42f));
            D.Rect(br, Color.Hex(0x2C3A4D), 4f);
            D.Border(br, Theme.AccentLine, 4f, 1f);
            Icons.Move(new Rect(br.x + 6, br.y + 4, 15, 15), Color.Hex(0xBFD8FF));
            Gui.LabelClipped(new Rect(br.x + 25, br.y, br.width - 29, br.height), txt, Theme.TextBright, TextAlign.Left, 11);
            D.SetClip(prevClip);
        }

        // ---------------------------------------------------------------- empty-area interactions (click = deselect, right click = menu)
        if (!app.HierDragActive && content.Contains(In.MousePos) && !overScrollbar && !popupOpen)
        {
            bool overAnyRow = false;
            foreach (var kv in _rowRectsCache) if (kv.Value.Contains(In.MousePos)) { overAnyRow = true; break; }
            bool overHeader = headerOnScreen && header.Contains(In.MousePos);
            if (!overAnyRow && !overHeader)
            {
                if (In.LeftPressed) app.Deselect();
                else if (In.RightPressed) OpenEmptyContextMenu(app, In.MousePos);
            }
        }
    }

    static void DrawHighlightedName(string name, float x, Rect row, float maxW, Color baseCol, Color hlCol, string needle)
    {
        if (string.IsNullOrEmpty(name)) return;
        int mi = string.IsNullOrEmpty(needle) ? -1 : name.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        if (mi < 0 || Gui.TextWidth(name, 12) > maxW - 4f)
        {
            Gui.LabelClipped(new Rect(x - 2, row.y, maxW, row.height), name, baseCol, TextAlign.Left, 12);
            return;
        }
        float px = x;
        void Seg(string s, Color c)
        {
            if (s.Length == 0) return;
            float w = Gui.TextWidth(s, 12);
            Gui.Label(new Rect(px - 2, row.y, w + 8, row.height), s, c, TextAlign.Left, 12, true);
            px += w;
        }
        Seg(name[..mi], baseCol);
        Seg(name.Substring(mi, needle.Length), hlCol);
        Seg(name[(mi + needle.Length)..], baseCol);
    }

    // ================================================================== drag & drop
    static void UpdateHierarchyDrag(EditorApp app, Rect content, float originY)
    {
        // arm the drag once the pressed row is moved past a small threshold
        if (app.HierDragCand != null && !app.HierDragActive)
        {
            if (In.LeftDown && !app.Playing && Vector2.Distance(In.MousePos, _hierPressMouse) > 5f)
            {
                var cand = app.HierDragCand;
                app.HierDragActive = true;
                app.HierDragGo = cand;
                _hierDragList.Clear();
                if (app.Selection.Count > 1 && app.Selection.Contains(cand)) _hierDragList.AddRange(app.TopMostObjects(app.Selection));
                else _hierDragList.Add(cand);
                _hierExpandFrames = 0; _hierExpandTarget = null;
            }
            else if (!In.LeftDown && !In.LeftReleased) app.HierDragCand = null;
        }

        if (!app.HierDragActive || app.HierDragGo == null || _hierDragList.Count == 0)
        {
            if (!In.LeftDown && !In.LeftReleased) app.HierDragCand = null;
            return;
        }

        bool InDraggedTree(GameObject t)
        {
            foreach (var d in _hierDragList) if (t == d || EditorApp.IsDescendantOf(t, d)) return true;
            return false;
        }
        bool ValidParent(GameObject par)
        {
            foreach (var d in _hierDragList) if (par == d || EditorApp.IsDescendantOf(par, d)) return false;
            return true;
        }

        GameObject dropParent = null; int dropIndex = -1; bool dropValid = false; int indicator = 0; // 1 = insertion line, 2 = drop-as-child highlight
        Rect lineRect = default, childRect = default;
        bool overContent = content.Contains(In.MousePos) && In.MousePos.x < content.xMax - 14f;

        // drag auto-scroll: holding near the top / bottom edge scrolls the tree
        float totalH = HierHeaderH + _hierRows.Count * HierRowH + 32f;
        if (overContent && totalH > content.height)
        {
            float sy = Gui.GetScroll("hierarchy").Y;
            if (In.MousePos.y < content.y + 16f) Gui.SetScrollY("hierarchy", sy - 7f);
            else if (In.MousePos.y > content.yMax - 16f) Gui.SetScrollY("hierarchy", sy + 7f);
        }

        if (overContent)
        {
            HierRow overRow = null; Rect overRect = default;
            for (int i = 0; i < _hierRows.Count; i++)
            {
                var hr = _hierRows[i];
                if (!_rowRectsCache.TryGetValue(hr.Go, out var rr)) continue;
                if (rr.Contains(In.MousePos)) { overRow = hr; overRect = rr; break; }
            }
            if (overRow != null)
            {
                var tgo = overRow.Go;
                if (!InDraggedTree(tgo))
                {
                    float ry = (In.MousePos.y - overRect.y) / HierRowH;
                    var par = tgo.Transform.Parent?.GameObject;
                    if ((ry < 0.28f || ry > 0.72f) && ValidParent(par))
                    {
                        // sibling insertion: line above / below the hovered row
                        int idx = app.SiblingIndexIn(par, tgo);
                        if (ry > 0.5f) idx++;
                        float ly = ry < 0.5f ? overRect.y : overRect.yMax;
                        lineRect = new Rect(content.x + 6, ly - 1f, content.width - 16, 2f);
                        dropParent = par; dropIndex = idx; dropValid = true; indicator = 1;
                        _hierExpandTarget = null; _hierExpandFrames = 0;
                    }
                    else if (ry >= 0.28f && ry <= 0.72f && ValidParent(tgo))
                    {
                        // drop as (last) child of the hovered object
                        dropParent = tgo; dropIndex = -1; dropValid = true; indicator = 2; childRect = overRect;
                        // hovering the middle of a collapsed parent for a moment auto-expands it
                        if (overRow.HasChildren && overRow.Collapsed)
                        {
                            if (_hierExpandTarget == tgo) _hierExpandFrames++;
                            else { _hierExpandTarget = tgo; _hierExpandFrames = 0; }
                            if (_hierExpandFrames > 34) { app.Collapsed.Remove(tgo.InstanceId); _hierExpandFrames = 0; app.HierarchyRevealPending = true; }
                        }
                        else { _hierExpandTarget = null; _hierExpandFrames = 0; }
                    }
                }
            }
            else
            {
                // empty area below the last row -> move to the scene root (appended at the end)
                float lastBottom = originY + HierHeaderH + _hierRows.Count * HierRowH;
                bool belowLast = In.MousePos.y > lastBottom && _hierRows.Count > 0;
                bool emptyScene = _hierRows.Count == 0 && In.MousePos.y > originY + HierHeaderH;
                if (belowLast || emptyScene)
                {
                    dropParent = null; dropIndex = -1; dropValid = true; indicator = 1;
                    lineRect = new Rect(content.x + 6, (_hierRows.Count > 0 ? lastBottom : originY + HierHeaderH) + 1f, content.width - 16, 2f);
                }
            }
        }

        // ---- indicators
        if (dropValid)
        {
            if (indicator == 1)
            {
                D.Shadow(lineRect, 1f, 3f, new Color(0.30f, 0.60f, 1f, 0.55f));
                D.Rect(lineRect, Theme.AccentLine, 1f);
                D.Circle(new Vector2(lineRect.x, lineRect.center.y), 3.4f, Theme.AccentLine);
                D.Circle(new Vector2(lineRect.xMax, lineRect.center.y), 3.4f, Theme.AccentLine);
            }
            else
            {
                D.Rect(childRect, new Color(0.30f, 0.55f, 0.95f, 0.24f), 2f);
                D.Border(childRect, Theme.AccentLine, 2f, 1.6f);
            }
        }

        // ---- release / cancel
        if (In.LeftReleased)
        {
            if (dropValid && _hierDragList.Count > 0)
            {
                var moved = new List<GameObject>(_hierDragList);
                if (indicator == 2 && dropParent != null) app.Collapsed.Remove(dropParent.InstanceId);
                app.MoveObjects(moved, dropParent, dropIndex);
                app.HierarchyRevealPending = true;
            }
            app.HierDragCand = null; app.HierDragGo = null; app.HierDragActive = false; _hierDragList.Clear();
            _hierExpandTarget = null; _hierExpandFrames = 0;
        }
        else if (!In.LeftDown)
        {
            app.HierDragCand = null; app.HierDragGo = null; app.HierDragActive = false; _hierDragList.Clear();
            _hierExpandTarget = null; _hierExpandFrames = 0;
        }
    }

    // ================================================================== context menus
    static void OpenHierPopup(string id, Rect anchor, float width, Action<Rect> content)
    {
        _ctxItemRects.Clear();
        Gui.OpenPopup(id, anchor, width, content);
    }

    static float HierMenuHeight(List<HierMenuItem> items)
    {
        float h = 8;
        foreach (var it in items) h += it.sep ? 9 : (it.header ? 21 : 23);
        return h;
    }

    /// <summary>Popup anchor that puts a menu of the given size next to the cursor and flips above it when it would leave the window.</summary>
    static Rect PopupAnchorAt(EditorApp app, Vector2 mouse, float width, float height)
    {
        float winW = app._rectStatus.width > 0 ? app._rectStatus.width : 1600f;
        float winH = app._rectStatus.yMax > 0 ? app._rectStatus.yMax : 900f;
        float x = Mathf.Clamp(mouse.x, 4f, MathF.Max(4f, winW - width - 4f));
        float top = mouse.y - 6f;
        if (top + height > winH - 6f) top = MathF.Max(4f, mouse.y - height - 10f);
        return new Rect(x, top - 13f, 1, 10);
    }

    static void DrawHierMenu(Rect pr, List<HierMenuItem> items)
    {
        float h = HierMenuHeight(items);
        var bg = new Rect(pr.x, pr.y, pr.width, h);
        D.Shadow(bg, 4, 8, new Color(0, 0, 0, 0.45f));
        D.Rect(bg, Color.Hex(0x383838), 4f);
        D.Border(bg, Theme.Border, 4f, 1f);
        float y = bg.y + 4;
        foreach (var it in items)
        {
            if (it.sep) { D.Rect(new Rect(bg.x + 8, y + 4, bg.width - 16, 1), Color.Hex(0x4A4A4A)); y += 9; continue; }
            if (it.header)
            {
                Gui.LabelClipped(new Rect(bg.x + 11, y, bg.width - 22, 21), it.label, Theme.TextDim, TextAlign.Left, 11);
                y += 21; continue;
            }
            var row = new Rect(bg.x + 3, y, bg.width - 6, 22);
            bool hover = it.enabled && Gui.Hover(row);
            if (hover) D.Rect(row, Theme.Selection, 3f);
            Gui.LabelClipped(new Rect(row.x + 13, row.y, row.width - 86, row.height), it.label, it.enabled ? (hover ? Theme.SelectionText : Theme.Text) : Theme.TextDisabled, TextAlign.Left, 12);
            if (!string.IsNullOrEmpty(it.shortcut)) Gui.Label(new Rect(row.xMax - 66, row.y, 60, row.height), it.shortcut, it.enabled ? Theme.TextDim : Theme.TextDisabled, TextAlign.Right, 11);
            _ctxItemRects[it.label] = row;
            if (hover && In.LeftPressed) { Gui.Pressed(row); it.action?.Invoke(); Gui.RequestPopupClose(); }
            y += 23;
        }
    }

    static void OpenObjectContextMenu(EditorApp app, GameObject go, Vector2 mouse)
    {
        if (go == null || go.IsDestroyed) return;
        bool multi = app.Selection.Count > 1 && app.Selection.Contains(go);
        var items = new List<HierMenuItem>
        {
            HHead(multi ? $"{app.Selection.Count} objects selected" : go.Name),
            HItem("Cut", () => app.CutSelected(), "Ctrl+X", !app.Playing),
            HItem("Copy", () => app.CopySelected(), "Ctrl+C"),
            HItem("Paste", () => app.PasteClipboard(go), "Ctrl+V", app.HasClipboard && !app.Playing),
            HItem("Paste As Sibling", () => app.PasteAfter(go), "", app.HasClipboard && !app.Playing),
            HItem("Duplicate", () => app.DuplicateSelected(), "Ctrl+D", !app.Playing),
            HItem("Rename", () => app.StartRename(go), "F2", !app.Playing && !multi),
            HItem("Delete", () => app.DeleteSelected(), "Del", !app.Playing),
            HSep(),
            HItem("Create Empty", () => app.CreateEmptyObject(go.Transform.Parent?.GameObject), "", !app.Playing),
            HItem("Create Empty Child", () => app.CreateEmptyObject(go), "", !app.Playing),
            HItem("Create Cube Child", () => app.CreatePrimitiveObject("Cube", "Red Paint", "Cube", go), "", !app.Playing),
            HItem("Create Sphere Child", () => app.CreatePrimitiveObject("Sphere", "Gold", "Sphere", go), "", !app.Playing),
            HSep(),
            HItem("Set as First Sibling", () => app.MoveObjects(new[] { go }, go.Transform.Parent?.GameObject, 0), "", !app.Playing && !multi),
            HItem("Set as Last Sibling", () => app.MoveObjects(new[] { go }, go.Transform.Parent?.GameObject, -1), "", !app.Playing && !multi),
            HItem(go.ActiveSelf ? "Deactivate" : "Activate", () => app.ToggleActive(go)),
            HSep(),
            HItem("Expand All Children", () => app.ExpandRecursive(go), "", go.Transform.ChildCount > 0),
            HItem("Collapse All Children", () => app.CollapseRecursive(go), "", go.Transform.ChildCount > 0),
            HItem("Select Children", () => app.SelectChildren(go), "", go.Transform.ChildCount > 0),
            HItem("Select All Descendants", () => app.SelectDescendants(go), "", go.Transform.ChildCount > 0),
            HSep(),
            HItem("Frame Selected", () => { app.Select(go); app.FrameSelected(); }, "F"),
        };
        var anchor = PopupAnchorAt(app, mouse, 240, HierMenuHeight(items));
        OpenHierPopup("hier-ctx", anchor, 240, pr => DrawHierMenu(pr, items));
    }

    static void OpenSceneContextMenu(EditorApp app, Vector2 mouse)
    {
        var items = new List<HierMenuItem>
        {
            HHead(app.Scene?.Name ?? "Scene"),
            HItem("Save Scene", () => app.SaveScene(), "Ctrl+S"),
            HItem("New Scene", () => app.LoadScene("Assets/Scenes/Untitled.scene")),
            HItem("Open Sample Scene", () => app.LoadScene(app.DefaultSceneRel)),
            HSep(),
            HItem("Paste at Root", () => app.PasteClipboard(null), "Ctrl+V", app.HasClipboard && !app.Playing),
            HItem("Create Empty", () => app.CreateEmptyObject(null), "", !app.Playing),
            HSep(),
            HItem("Expand All", () => app.ExpandAll()),
            HItem("Collapse All", () => app.CollapseAll()),
            HItem("Select All", () => app.SelectAll(), "Ctrl+A"),
        };
        var anchor = PopupAnchorAt(app, mouse, 224, HierMenuHeight(items));
        OpenHierPopup("hier-scene-ctx", anchor, 224, pr => DrawHierMenu(pr, items));
    }

    static void OpenEmptyContextMenu(EditorApp app, Vector2 mouse)
    {
        var items = new List<HierMenuItem>
        {
            HItem("Paste at Root", () => app.PasteClipboard(null), "Ctrl+V", app.HasClipboard && !app.Playing),
            HItem("Create Empty", () => app.CreateEmptyObject(null), "", !app.Playing),
            HSep(),
            HItem("Expand All", () => app.ExpandAll()),
            HItem("Collapse All", () => app.CollapseAll()),
            HItem("Select All", () => app.SelectAll(), "Ctrl+A"),
        };
        var anchor = PopupAnchorAt(app, mouse, 200, HierMenuHeight(items));
        OpenHierPopup("hier-empty-ctx", anchor, 200, pr => DrawHierMenu(pr, items));
    }

    static void OpenCreateMenu(EditorApp app, Vector2 mouse)
    {
        var sel = app.SelectedObject;
        var items = new List<HierMenuItem>
        {
            HHead("Create"),
            HItem("Create Empty", () => app.CreateEmptyObject(null), "", !app.Playing),
            HItem("Create Empty Child", () => app.CreateEmptyObject(sel), "", sel != null && !app.Playing),
            HSep(),
            HHead("3D Object"),
            HItem("Cube", () => app.CreatePrimitiveObject("Cube", "Red Paint", "Cube"), "", !app.Playing),
            HItem("Sphere", () => app.CreatePrimitiveObject("Sphere", "Gold", "Sphere"), "", !app.Playing),
            HItem("Plane", () => app.CreatePrimitiveObject("Plane", "Ground Tiles", "Plane"), "", !app.Playing),
            HItem("Torus", () => app.CreatePrimitiveObject("Torus", "Chrome", "Torus"), "", !app.Playing),
            HItem("Cylinder", () => app.CreatePrimitiveObject("Cylinder", "Metal Panels", "Cylinder"), "", !app.Playing),
            HSep(),
            HHead("Light"),
            HItem("Directional Light", () => app.CreateLightObject(LightType.Directional), "", !app.Playing),
            HItem("Point Light", () => app.CreateLightObject(LightType.Point), "", !app.Playing),
            HItem("Spot Light", () => app.CreateLightObject(LightType.Spot), "", !app.Playing),
            HItem("Camera", () => app.CreateCameraObject(), "", !app.Playing),
        };
        var anchor = PopupAnchorAt(app, mouse, 224, HierMenuHeight(items));
        OpenHierPopup("hier-create", anchor, 224, pr => DrawHierMenu(pr, items));
    }
}
