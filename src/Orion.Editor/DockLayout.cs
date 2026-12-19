using System.Text.Json.Nodes;
using Orion.UI;

namespace Orion.Editor;

/// <summary>
/// Unity-style docking layout: a binary split tree of tab stacks plus floating panels.
/// Tabs can be dragged to another stack (center = add tab) or to its edges (split), dragged out to float,
/// floating panels can be moved/resized and docked back, splitters resize regions, double-click a tab to maximize.
/// </summary>
public sealed class DockManager
{
    public abstract class Node { public Split Parent; }
    public sealed class Split : Node
    {
        public bool Horizontal;
        public float Ratio = 0.5f;
        public Node A, B;
    }
    public sealed class Stack : Node
    {
        public readonly List<string> Tabs = new();
        public string Active;
    }
    public sealed class Float
    {
        public Stack Stack;
        public Rect Rect;
    }

    public const float TabBarH = 24f, FloatTitleH = 24f, SplitterW = 4f;
    public const float MinStackW = 120f, MinStackH = 76f;
    public const float FloatMinW = 240f, FloatMinH = 150f;

    public static readonly (string id, string title)[] PanelDefs =
    {
        ("hierarchy", "Hierarchy"), ("scene", "Scene"), ("game", "Game"), ("inspector", "Inspector"),
        ("project", "Project"), ("console", "Console"), ("animation", "Animation"),
        ("shadergraph", "Shader Graph"), ("animator", "Animator"), ("debugger", "Rendering Debugger"),
    };
    public static string TitleOf(string id)
    {
        foreach (var p in PanelDefs) if (p.id == id) return p.title;
        return id ?? "";
    }
    public static bool IsValidPanel(string id) { foreach (var p in PanelDefs) if (p.id == id) return true; return false; }

    public Node Root;
    public readonly List<Float> Floats = new();
    public Rect DockArea;

    // computed layout of the last pass
    readonly List<(Stack stack, Rect rect)> _leaves = new();
    readonly List<(Split split, Rect area, Rect handle)> _splitters = new();

    // interaction state
    string _candTab, _dragTab;
    Stack _candSource, _dragSourceStack;
    Float _dragSourceFloat, _floatDrag, _floatResize;
    bool _floatDragPast;
    Vector2 _pressMouse, _floatGrab;
    bool _dragActive;
    Split _dragSplitter; Rect _dragSplitterArea;
    Stack _dropStack, _overStack; int _dropZone; // 0 none, 1 center, 2 left, 3 right, 4 top, 5 bottom

    // Visual Studio style dock guide: a 5-button compass anchored next to the cursor while hovering a target panel
    bool _guideActive;
    Stack _guideTarget;
    Rect _guideAnchor;
    int _guidePicked;
    const float GuideCell = 30f, GuideGap = 3f, GuideSize = GuideCell * 3 + GuideGap * 2;
    static readonly (int col, int row, int zone)[] GuideCells = { (1, 0, 4), (0, 1, 2), (1, 1, 1), (2, 1, 3), (1, 2, 5) };
    string _maximized;
    // true while a dragged tab / float would become (or stay) a floating window if released now
    bool _dragFloatHint;
    // rects of the tab context menu items ("dockmenu/float", "dockmenu/dock", "dockmenu/max", "dockmenu/close") for automated tests
    static readonly Dictionary<string, Rect> _tabMenuRects = new();
    public static bool TryGetTabMenuItemRect(string itemId, out Rect rect)
    {
        rect = default;
        return itemId != null && _tabMenuRects.TryGetValue(itemId, out rect);
    }

    // Where a closed panel was docked / floating so reopening it puts it back "in the last place" (like other panels).
    sealed class PanelPlace
    {
        public bool Floating;
        public Rect FloatRect;
        public string[] Tabs = Array.Empty<string>(); // sibling tabs of the shared stack, or the tabs of the sibling region (solo leaf)
        public bool Solo;                              // true: the panel was alone in its leaf -> recreate the split around the old region
        public bool SplitHorizontal;
        public float SplitRatio = 0.5f;
        public bool WasA;
        public int Index;
    }
    readonly Dictionary<string, PanelPlace> _lastPlace = new();

    /// <summary>True when a closed panel remembers a dock / float location it will reopen at.</summary>
    public bool HasRememberedPlace(string id) => id != null && _lastPlace.ContainsKey(id);

    public bool DraggingTab => _dragActive;
    public string Maximized => _maximized;
    /// <summary>True while the tab being dragged is outside every valid dock target (releasing would float it).</summary>
    public bool DragWouldFloat => _dragFloatHint;

    static UIDrawList D => Gui.Draw;
    static UIInput In => Gui.In;

    // ================================================================== default layout / reset
    public static DockManager CreateDefault()
    {
        var dm = new DockManager();
        dm.Root = BuildDefaultTree();
        return dm;
    }

    static Split MakeSplit(bool horizontal, float ratio, Node a, Node b)
    {
        var s = new Split { Horizontal = horizontal, Ratio = ratio, A = a, B = b };
        a.Parent = s; b.Parent = s;
        return s;
    }

    static Stack Stk(params string[] tabs) { var s = new Stack(); s.Tabs.AddRange(tabs); s.Active = tabs.Length > 0 ? tabs[0] : null; return s; }

    static Node BuildDefaultTree()
    {
        var hierarchy = Stk("hierarchy");
        var centerTop = MakeSplit(true, 0.74f, Stk("scene", "game"), Stk("inspector"));
        var centerBottom = MakeSplit(true, 0.74f, Stk("project", "console"), Stk("animation"));
        var right = MakeSplit(false, 0.735f, centerTop, centerBottom);
        return MakeSplit(true, 0.162f, hierarchy, right);
    }

    public void ResetDefault()
    {
        Root = BuildDefaultTree();
        Floats.Clear();
        _maximized = null; _dragActive = false; _dragTab = null; _dragSplitter = null; _guideActive = false;
        _candTab = null; _candSource = null; _dragSourceStack = null; _dragSourceFloat = null;
        _floatDrag = null; _floatResize = null; _floatDragPast = false; _dragFloatHint = false;
        _dropStack = null; _dropZone = 0; _overStack = null; _tabMenuRects.Clear();
        _lastPlace.Clear();
    }

    // ================================================================== layout computation
    static float MinW(Node n) => n switch
    {
        Stack => MinStackW,
        Split s => s.Horizontal ? MinW(s.A) + MinW(s.B) + SplitterW : MathF.Max(MinW(s.A), MinW(s.B)),
        _ => MinStackW
    };
    static float MinH(Node n) => n switch
    {
        Stack => MinStackH,
        Split s => s.Horizontal ? MathF.Max(MinH(s.A), MinH(s.B)) : MinH(s.A) + MinH(s.B) + SplitterW,
        _ => MinStackH
    };

    public void ComputeLayout(Rect area)
    {
        DockArea = area;
        _leaves.Clear(); _splitters.Clear();
        if (Root != null) LayoutNode(Root, area);
    }

    void LayoutNode(Node n, Rect r)
    {
        if (n is Stack st) { _leaves.Add((st, r)); return; }
        var sp = (Split)n;
        if (sp.Horizontal)
        {
            float avail = MathF.Max(1f, r.width - SplitterW);
            float minA = MinW(sp.A), minB = MinW(sp.B);
            float wa = avail * sp.Ratio;
            if (avail >= minA + minB) wa = Mathf.Clamp(wa, minA, avail - minB);
            else wa = avail * sp.Ratio;
            var ra = new Rect(r.x, r.y, wa, r.height);
            var rb = new Rect(r.x + wa + SplitterW, r.y, MathF.Max(1f, r.width - wa - SplitterW), r.height);
            _splitters.Add((sp, r, new Rect(r.x + wa, r.y, SplitterW, r.height)));
            LayoutNode(sp.A, ra); LayoutNode(sp.B, rb);
        }
        else
        {
            float avail = MathF.Max(1f, r.height - SplitterW);
            float minA = MinH(sp.A), minB = MinH(sp.B);
            float ha = avail * sp.Ratio;
            if (avail >= minA + minB) ha = Mathf.Clamp(ha, minA, avail - minB);
            else ha = avail * sp.Ratio;
            var ra = new Rect(r.x, r.y, r.width, ha);
            var rb = new Rect(r.x, r.y + ha + SplitterW, r.width, MathF.Max(1f, r.height - ha - SplitterW));
            _splitters.Add((sp, r, new Rect(r.x, r.y + ha, r.width, SplitterW)));
            LayoutNode(sp.A, ra); LayoutNode(sp.B, rb);
        }
    }

    // ================================================================== queries
    public bool ContainsPanel(string id)
    {
        if (Root != null && FindStack(Root, id, out _)) return true;
        foreach (var f in Floats) if (f.Stack.Tabs.Contains(id)) return true;
        return false;
    }

    static bool FindStack(Node n, string id, out Stack found)
    {
        found = null;
        if (n == null) return false;
        if (n is Stack st) { if (st.Tabs.Contains(id)) { found = st; return true; } return false; }
        var sp = (Split)n;
        return FindStack(sp.A, id, out found) || FindStack(sp.B, id, out found);
    }

    Float FindFloat(string id)
    {
        foreach (var f in Floats) if (f.Stack.Tabs.Contains(id)) return f;
        return null;
    }

    /// <summary>Content rect (the rect passed to the panel's draw function) when the panel is currently the visible tab of its stack.</summary>
    public bool TryGetPanelContentRect(string id, out Rect rect, bool requireActive = true)
    {
        rect = default;
        if (_maximized != null)
        {
            if (Root != null && FindStack(Root, _maximized, out var ms) && ms.Tabs.Contains(id) && (!requireActive || ms.Active == id))
            { rect = new Rect(DockArea.x, DockArea.y + TabBarH, DockArea.width, DockArea.height - TabBarH); return true; }
            return false;
        }
        if (Root != null && FindStack(Root, id, out var st))
        {
            if (requireActive && st.Active != id) return false;
            foreach (var (stack, r) in _leaves)
                if (stack == st) { rect = new Rect(r.x, r.y + TabBarH, r.width, r.height - TabBarH); return true; }
            return false;
        }
        foreach (var f in Floats)
            if (f.Stack.Tabs.Contains(id))
            {
                if (requireActive && f.Stack.Active != id) return false;
                rect = new Rect(f.Rect.x + 1, f.Rect.y + FloatTitleH, f.Rect.width - 2, f.Rect.height - FloatTitleH - 1);
                return true;
            }
        return false;
    }

    public void Activate(string id)
    {
        if (Root != null && FindStack(Root, id, out var st)) { st.Active = id; return; }
        var f = FindFloat(id);
        if (f != null) { f.Stack.Active = id; Floats.Remove(f); Floats.Add(f); }
    }

    /// <summary>True when the panel is currently visible as the active tab of its stack (or is the maximized panel).</summary>
    public bool IsVisibleActive(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        if (_maximized != null) return _maximized == id && ContainsPanel(id);
        if (Root != null && FindStack(Root, id, out var st)) return st.Active == id;
        var f = FindFloat(id);
        return f != null && f.Stack.Active == id;
    }

    /// <summary>Active tab of the tab group that contains <paramref name="id"/> (docked or floating), or null when the panel is closed.</summary>
    public string ActiveTabInStackWith(string id)
    {
        if (Root != null && FindStack(Root, id, out var st)) return st.Active ?? st.Tabs.FirstOrDefault();
        var f = FindFloat(id);
        if (f != null) return f.Stack.Active ?? f.Stack.Tabs.FirstOrDefault();
        return null;
    }

    // ================================================================== panel open / close
    public void ClosePanel(string id)
    {
        RememberPlace(id);
        if (Root != null && FindStack(Root, id, out var st)) RemoveTabFromStack(st, id);
        var f = FindFloat(id);
        if (f != null)
        {
            f.Stack.Tabs.Remove(id);
            if (f.Stack.Active == id) f.Stack.Active = f.Stack.Tabs.FirstOrDefault();
            if (f.Stack.Tabs.Count == 0) Floats.Remove(f);
        }
        if (_maximized == id) _maximized = null;
    }

    void RemoveTabFromStack(Stack st, string id)
    {
        st.Tabs.Remove(id);
        if (st.Active == id) st.Active = st.Tabs.Count > 0 ? st.Tabs[0] : null;
        if (st.Tabs.Count == 0 && Root != null) CollapseStack(st);
    }

    /// <summary>Records where a panel currently lives (shared stack tab, solo leaf split, or floating window) before it is closed.</summary>
    void RememberPlace(string id)
    {
        var f = FindFloat(id);
        if (f != null)
        {
            _lastPlace[id] = new PanelPlace { Floating = true, FloatRect = f.Rect };
            return;
        }
        if (Root == null || !FindStack(Root, id, out var st)) return;
        var sibs = st.Tabs.Where(t => t != id).ToArray();
        if (sibs.Length > 0)
        {
            _lastPlace[id] = new PanelPlace { Tabs = sibs, Solo = false, Index = st.Tabs.IndexOf(id) };
            return;
        }
        // sole tab of its leaf: remember the sibling region so reopening recreates the same split
        var parent = st.Parent;
        if (parent == null) { _lastPlace[id] = new PanelPlace { Solo = true }; return; }
        Node sibling = ReferenceEquals(parent.A, st) ? parent.B : parent.A;
        var region = new List<string>();
        CollectTabsInSubtree(sibling, region);
        _lastPlace[id] = new PanelPlace
        {
            Solo = true, Tabs = region.ToArray(), SplitHorizontal = parent.Horizontal, SplitRatio = parent.Ratio,
            WasA = ReferenceEquals(parent.A, st),
        };
    }

    static void CollectTabsInSubtree(Node n, List<string> ids)
    {
        if (n is Stack st) { ids.AddRange(st.Tabs); return; }
        if (n is Split sp) { CollectTabsInSubtree(sp.A, ids); CollectTabsInSubtree(sp.B, ids); }
    }

    static void CollectIdsInSubtree(Node n, HashSet<string> ids)
    {
        if (n is Stack st) { foreach (var t in st.Tabs) ids.Add(t); return; }
        if (n is Split sp) { CollectIdsInSubtree(sp.A, ids); CollectIdsInSubtree(sp.B, ids); }
    }

    /// <summary>Finds the smallest subtree whose panels include every id in <paramref name="present"/> (the old sibling region).</summary>
    static bool FindRegionNode(Node n, HashSet<string> present, out Node region)
    {
        region = null;
        if (n == null) return false;
        if (n is Stack st)
        {
            if (present.All(p => st.Tabs.Contains(p))) { region = st; return true; }
            return false;
        }
        var sp = (Split)n;
        if (FindRegionNode(sp.A, present, out region)) return true;
        if (FindRegionNode(sp.B, present, out region)) return true;
        var all = new HashSet<string>();
        CollectIdsInSubtree(sp, all);
        if (present.All(all.Contains)) { region = sp; return true; }
        return false;
    }

    /// <summary>Reopens a closed panel at its remembered dock / float location. Returns false when that location no longer exists.</summary>
    bool TryRestorePlace(string id, PanelPlace place)
    {
        if (place.Floating)
        {
            var fs = new Stack(); fs.Tabs.Add(id); fs.Active = id;
            var r = place.FloatRect;
            if (DockArea.width > 10)
            {
                float w = Mathf.Clamp(r.width, FloatMinW, MathF.Max(FloatMinW, DockArea.width - 16f));
                float h = Mathf.Clamp(r.height, FloatMinH, MathF.Max(FloatMinH, DockArea.height - 16f));
                float x = Mathf.Clamp(r.x, DockArea.x + 4, MathF.Max(DockArea.x + 4, DockArea.xMax - w - 4));
                float y = Mathf.Clamp(r.y, DockArea.y + 4, MathF.Max(DockArea.y + 4, DockArea.yMax - h - 4));
                r = new Rect(x, y, w, h);
            }
            Floats.Add(new Float { Stack = fs, Rect = r });
            return true;
        }
        if (!place.Solo)
        {
            if (place.Tabs == null || place.Tabs.Length == 0) return false;
            Stack best = null; int bestMatch = 0;
            foreach (var (stack, _) in _leaves)
            {
                int match = 0;
                foreach (var t in place.Tabs) if (stack.Tabs.Contains(t)) match++;
                if (match > bestMatch) { bestMatch = match; best = stack; }
            }
            if (best == null) return false;
            int idx = Mathf.Clamp(place.Index, 0, best.Tabs.Count);
            best.Tabs.Insert(idx, id); best.Active = id;
            return true;
        }
        if (place.Tabs == null || place.Tabs.Length == 0) return false;
        var present = new HashSet<string>();
        foreach (var t in place.Tabs) if (ContainsPanel(t)) present.Add(t);
        if (present.Count == 0) return false;
        if (!FindRegionNode(Root, present, out var region) || region == null) return false;
        var ns = new Stack(); ns.Tabs.Add(id); ns.Active = id;
        var sp = new Split { Horizontal = place.SplitHorizontal, Ratio = Mathf.Clamp(place.SplitRatio, 0.08f, 0.92f) };
        var parent = region.Parent;
        bool regionWasA = parent != null && ReferenceEquals(parent.A, region);
        Node a = place.WasA ? ns : region;
        Node b = place.WasA ? region : ns;
        sp.A = a; sp.B = b; a.Parent = sp; b.Parent = sp;
        sp.Parent = parent;
        if (parent == null) Root = sp;
        else if (regionWasA) parent.A = sp;
        else parent.B = sp;
        return true;
    }

    void CollapseStack(Stack st)
    {
        var p = st.Parent;
        if (p == null) { Root = null; return; }
        Node sibling = ReferenceEquals(p.A, st) ? p.B : p.A;
        var gp = p.Parent;
        if (gp == null) { Root = sibling; sibling.Parent = null; }
        else
        {
            if (ReferenceEquals(gp.A, p)) gp.A = sibling; else gp.B = sibling;
            sibling.Parent = gp;
        }
        p.A = null; p.B = null;
    }

    /// <summary>Maximizes the stack containing the panel across the whole dock area (double-clicking its tab restores the layout).</summary>
    public void Maximize(string id)
    {
        if (!IsValidPanel(id) || !ContainsPanel(id)) return;
        _maximized = id;
    }
    /// <summary>Restores the normal dock layout when a panel is maximized.</summary>
    public void Unmaximize() => _maximized = null;

    public void OpenPanel(string id)
    {
        if (!IsValidPanel(id)) return;
        if (ContainsPanel(id)) { Activate(id); return; }
        if (Root == null) { Root = Stk(id); _lastPlace.Remove(id); return; }
        ComputeLayout(DockArea.width > 10 ? DockArea : new Rect(0, 0, 1600, 900));
        // reopen at the place it was last docked / floating (remembered when it was closed)
        if (_lastPlace.TryGetValue(id, out var place) && TryRestorePlace(id, place)) { _lastPlace.Remove(id); return; }
        // find the default sibling stack, else append to the first / largest leaf
        Stack target = null;
        var defTree = BuildDefaultTree();
        if (FindStack(defTree, id, out var defStack))
        {
            var siblings = defStack.Tabs.Where(t => t != id).ToList();
            foreach (var (stack, rect) in _leaves)
                if (stack.Tabs.Any(t => siblings.Contains(t))) { target = stack; break; }
        }
        // panels without a slot in the default layout (Shader Graph editor) open in the bottom-right dock stack next to Animation
        if (target == null) target = BottomRightLeaf();
        if (target == null) { Root = Stk(id); return; }
        target.Tabs.Add(id); target.Active = id;
    }

    // ================================================================== main draw / interaction
    public void Draw(EditorApp app, Rect area)
    {
        ComputeLayout(area);
        D.Rect(area, Theme.BgWindow);

        bool maximized = _maximized != null;
        if (maximized)
        {
            // draw only the stack containing the maximized panel across the whole dock area
            Stack mStack = null;
            if (Root != null && FindStack(Root, _maximized, out mStack)) { }
            if (mStack == null)
            {
                foreach (var f in Floats) if (f.Stack.Tabs.Contains(_maximized)) { mStack = f.Stack; break; }
            }
            if (mStack != null)
            {
                // tab drags must keep working while maximized: dragging the tab out restores the layout and detaches the panel
                DrawStack(app, mStack, area, true);
                UpdateTabDrag(app, area);
                return;
            }
            _maximized = null;
        }

        // floating windows cover (and block input to) the docked panels underneath.
        // Snapshot the layout lists: panel code (e.g. double-clicking an asset in the Project panel) may open / activate /
        // maximize another panel while it is being drawn, which calls ComputeLayout and rebuilds _leaves / _splitters.
        var floatSnapshot = Floats.ToArray();
        var leafSnapshot = _leaves.ToArray();
        foreach (var f in floatSnapshot) Gui.PushBlocker(f.Rect);
        foreach (var (stack, rect) in leafSnapshot) DrawStack(app, stack, rect, false);
        DrawSplitters(area);
        foreach (var f in floatSnapshot) Gui.PopBlocker();

        // floating windows: draw back-to-front; each float is blocked by the floats above it
        for (int i = 0; i < floatSnapshot.Length; i++)
        {
            var fi = floatSnapshot[i];
            for (int k = i + 1; k < floatSnapshot.Length; k++) Gui.PushBlocker(floatSnapshot[k].Rect);
            if (Floats.Contains(fi)) DrawFloat(app, fi, area);
            for (int k = i + 1; k < floatSnapshot.Length; k++) Gui.PopBlocker();
        }

        // tab drag: candidate activation, drop target detection, overlays & ghost
        UpdateTabDrag(app, area);
    }

    void DrawStack(EditorApp app, Stack st, Rect r, bool maximized)
    {
        if (r.width < 4 || r.height < 4) return;
        var bar = new Rect(r.x, r.y, r.width, TabBarH);
        D.Rect(bar, Theme.BgTabBar);
        D.Rect(new Rect(bar.x, bar.yMax - 1, bar.width, 1), Theme.Border);
        float x = bar.x + 2;
        string hidden = (_dragActive && _dragSourceStack == st) ? _dragTab : null;
        foreach (var tab in st.Tabs.ToArray())
        {
            if (tab == hidden) continue;
            bool active = st.Active == tab;
            float w = MathF.Max(66f, Gui.TextWidth(TitleOf(tab), 12) + 30f);
            var tr = new Rect(x, bar.y, MathF.Min(w, MathF.Max(40f, bar.xMax - x)), TabBarH - 1);
            if (tr.x >= bar.xMax - 6) break;
            bool hover = Gui.Hover(tr);
            Color accent = PanelAccent(tab);
            if (active)
            {
                D.Rect(tr, Theme.BgTabActive);
                D.Rect(new Rect(tr.x, tr.y, tr.width, 2), accent);
                D.Rect(new Rect(tr.x, tr.yMax - 1, tr.width, 1), Theme.BgTabActive);
            }
            else if (hover) D.Rect(tr, Theme.BgTabHover);
            Gui.LabelClipped(new Rect(tr.x + 10, tr.y, tr.width - (active ? 26 : 14), tr.height), TitleOf(tab), active ? Theme.TextBright : (hover ? Theme.Text : Theme.TextDim), TextAlign.Left, 12);

            if (active)
            {
                var closeR = new Rect(tr.xMax - 20, tr.y + 3, 17, 17);
                bool ch = Gui.Hover(closeR);
                if (ch) D.Rect(closeR, new Color(1, 1, 1, 0.14f), 3f);
                Icons.Close(new Rect(closeR.x + 3, closeR.y + 3, 11, 11), ch ? Theme.TextBright : Theme.TextDim);
                if (ch && In.LeftPressed)
                {
                    Gui.Pressed(closeR);
                    ClosePanel(tab);
                    return;
                }
            }

            if (hover && In.RightPressed && !Gui.PopupOpen && !Gui.InPopup)
            {
                // tab context menu: Float / Dock, Maximize / Restore, Close
                st.Active = tab;
                OpenTabMenu(tab, false, In.MousePos);
            }
            if (hover && In.LeftPressed && !Gui.InPopup)
            {
                // select tab and arm a potential drag (dragging works in maximized mode too: the panel un-maximizes when detached)
                st.Active = tab;
                if (In.DoubleClick)
                {
                    _maximized = _maximized == tab ? null : tab;
                    Gui.Pressed(tr);
                }
                else
                {
                    _candTab = tab; _candSource = st; _dragSourceFloat = null; _pressMouse = In.MousePos;
                    Gui.Pressed(tr);
                }
            }
            x += tr.width + 1;
        }

        // content
        var content = new Rect(r.x, r.y + TabBarH, r.width, r.height - TabBarH);
        string activeTab = st.Active;
        if (string.IsNullOrEmpty(activeTab) || !st.Tabs.Contains(activeTab)) { activeTab = st.Tabs.FirstOrDefault(); st.Active = activeTab; }
        if (activeTab != null && hidden != activeTab)
        {
            // when the active tab is currently dragged out, keep the panel unpainted (or show the previous one)
            Panels.DrawPanel(app, activeTab, content);
        }
        else
        {
            D.Rect(content, Theme.BgPanel);
            D.Border(content, Theme.Border, 0, 1f);
        }
    }

    Stack BottomRightLeaf()
    {
        Stack best = null; float bestScore = float.MinValue;
        foreach (var (stack, rect) in _leaves)
        {
            float score = (rect.x + rect.width) + (rect.y + rect.height);
            if (score > bestScore) { bestScore = score; best = stack; }
        }
        return best;
    }

    static Color PanelAccent(string id) => id switch
    {
        "animation" => Color.Hex(0xE0A030),
        "console" => Color.Hex(0xE0A030),
        "game" => Color.Hex(0x54B45A),
        "scene" => Color.Hex(0x3B82D6),
        "shadergraph" => Color.Hex(0xE08A3C),
        "animator" => Color.Hex(0x3FA06B),
        _ => Color.Hex(0x3B82D6),
    };

    void DrawSplitters(Rect area)
    {
        foreach (var (split, sArea, handle) in _splitters)
        {
            bool hover = Gui.HoverRaw(handle) && !Gui.PopupOpen;
            if (hover && In.LeftPressed && _dragSplitter == null && !_dragActive)
            {
                _dragSplitter = split; _dragSplitterArea = sArea; _pressMouse = In.MousePos;
                Gui.Pressed(handle);
            }
            if (_dragSplitter == split)
            {
                if (!In.LeftDown && !In.LeftReleased) { _dragSplitter = null; }
                else if (In.LeftDown)
                {
                    var a = _dragSplitterArea;
                    if (split.Horizontal)
                    {
                        float avail = a.width - SplitterW;
                        float minA = MathF.Min(MinW(split.A), avail * 0.9f), minB = MathF.Min(MinW(split.B), avail * 0.9f);
                        float newA = In.MousePos.x - a.x - SplitterW * 0.5f;
                        if (avail > minA + minB) newA = Mathf.Clamp(newA, minA, avail - minB);
                        split.Ratio = Mathf.Clamp01(newA / avail);
                    }
                    else
                    {
                        float avail = a.height - SplitterW;
                        float minA = MathF.Min(MinH(split.A), avail * 0.9f), minB = MathF.Min(MinH(split.B), avail * 0.9f);
                        float newA = In.MousePos.y - a.y - SplitterW * 0.5f;
                        if (avail > minA + minB) newA = Mathf.Clamp(newA, minA, avail - minB);
                        split.Ratio = Mathf.Clamp01(newA / avail);
                    }
                }
            }
            Color hc = _dragSplitter == split ? new Color(0.29f, 0.51f, 0.84f, 0.95f) : (hover ? new Color(1, 1, 1, 0.14f) : new Color(0, 0, 0, 0));
            if (hc.a > 0.01f) D.Rect(handle, hc);
        }
    }

    // ================================================================== dock zones & drop
    Stack LeafAt(Vector2 p)
    {
        foreach (var (stack, r) in _leaves)
            if (r.Contains(p)) return stack;
        return null;
    }

    Float FloatAt(Vector2 p)
    {
        foreach (var f in Floats) if (f.Rect.Contains(p)) return f;
        return null;
    }

    /// <summary>Compass drop zone: mouse direction from the panel centre decides the zone; centre square = add as tab.</summary>
    int ZoneOf(Rect r, Vector2 p)
    {
        if (!r.Contains(p)) return 0;
        float nx = (p.x - r.x) / MathF.Max(1f, r.width) * 2f - 1f;   // -1 left .. 1 right
        float ny = (p.y - r.y) / MathF.Max(1f, r.height) * 2f - 1f;  // -1 top .. 1 bottom
        float ax = MathF.Abs(nx), ay = MathF.Abs(ny);
        if (ax < 0.42f && ay < 0.42f) return 1;                      // centre -> add as tab
        if (ax >= ay) return nx < 0 ? 2 : 3;                         // left / right
        return ny < 0 ? 4 : 5;                                       // top / bottom
    }

    /// <summary>Indicator region: the exact half (or the whole panel for the tab zone) that the dragged panel will occupy.</summary>
    static Rect ZoneRect(Rect leaf, int zone)
    {
        float hw = leaf.width * 0.5f, hh = leaf.height * 0.5f;
        switch (zone)
        {
            case 2: return new Rect(leaf.x, leaf.y, hw, leaf.height);
            case 3: return new Rect(leaf.x + hw, leaf.y, leaf.width - hw, leaf.height);
            case 4: return new Rect(leaf.x, leaf.y, leaf.width, hh);
            case 5: return new Rect(leaf.x, leaf.y + hh, leaf.width, leaf.height - hh);
            default: return leaf;
        }
    }

    Rect LeafRect(Stack st)
    {
        foreach (var (s, r) in _leaves) if (s == st) return r;
        return default;
    }

    static Rect GuideCellRect(Rect anchor, int col, int row)
        => new(anchor.x + col * (GuideCell + GuideGap), anchor.y + row * (GuideCell + GuideGap), GuideCell, GuideCell);

    Rect GuideBounds => new(_guideAnchor.x - 5, _guideAnchor.y - 5, GuideSize + 10, GuideSize + 10);

    int GuideButtonAt(Vector2 p)
    {
        if (!_guideActive) return 0;
        foreach (var (c, r, z) in GuideCells) if (GuideCellRect(_guideAnchor, c, r).Contains(p)) return z;
        return 0;
    }

    Rect StartGuideAnchor(Rect targetLeaf)
    {
        // the 3x3 compass is centred on the target panel: the 5 buttons sit right in the middle of that panel,
        // matching the half/centre regions so the highlighted button is always the direction the pointer points to
        float cx = targetLeaf.x + targetLeaf.width * 0.5f;
        float cy = targetLeaf.y + targetLeaf.height * 0.5f;
        return new Rect(cx - GuideSize * 0.5f, cy - GuideSize * 0.5f, GuideSize, GuideSize);
    }

    void DrawTargetHighlight()
    {
        if (_dropStack == null || _dropZone == 0) return;
        var leafRect = LeafRect(_dropStack);
        if (leafRect.width < 8 || leafRect.height < 8) return;
        var zr = ZoneRect(leafRect, _dropZone);
        D.Rect(zr, new Color(0.231f, 0.51f, 0.84f, _dropZone == 1 ? 0.09f : 0.16f), 2f);
        D.Border(zr, new Color(0.42f, 0.68f, 1f, _dropZone == 1 ? 0.5f : 0.7f), 2f, 1.2f);
    }

    /// <summary>Translucent window preview following the cursor while a docked tab is dragged (Visual Studio style).</summary>
    void DrawTabGhost(EditorApp app)
    {
        if (!_dragActive || _dragTab == null) return;
        Rect src = _dragSourceStack != null ? LeafRect(_dragSourceStack) : default;
        if (src.width < 10 || src.height < 10) src = new Rect(0, 0, 420, 300);
        float scale = MathF.Min(1f, MathF.Min(360f / src.width, 250f / MathF.Max(1f, src.height)));
        float gw = MathF.Max(170f, src.width * scale), gh = MathF.Max(110f, src.height * scale);
        float fracX = Mathf.Clamp((_pressMouse.x - src.x) / MathF.Max(1f, src.width), 0.04f, 0.92f);
        var gr = new Rect(In.MousePos.x - fracX * gw, In.MousePos.y - 10f, gw, gh);
        var prevClip = D.Clip; D.SetClip(UIDrawList.InfiniteClip);
        D.Shadow(gr, 6, 14, new Color(0, 0, 0, 0.5f));
        D.Rect(gr, new Color(0.165f, 0.165f, 0.175f, 0.78f), 5f);
        D.Border(gr, new Color(0.42f, 0.68f, 1f, 0.85f), 5f, 1.4f);
        var hd = new Rect(gr.x + 1, gr.y + 1, gr.width - 2, 23);
        D.Rect(hd, new Color(0.235f, 0.235f, 0.245f, 0.92f), 4f);
        D.Rect(new Rect(hd.x, hd.y + 19, hd.width, 4), new Color(0.165f, 0.165f, 0.175f, 0.78f));
        D.Rect(new Rect(hd.x + 6, hd.y, MathF.Min(hd.width - 12, Gui.TextWidth(TitleOf(_dragTab), 12) + 18), 2), PanelAccent(_dragTab), 1f);
        Gui.LabelClipped(new Rect(hd.x + 10, hd.y, hd.width - 16, hd.height), TitleOf(_dragTab), new Color(0.94f, 0.94f, 0.94f, 0.96f), TextAlign.Left, 12);
        // faint skeleton so the ghost reads as a translucent "panel preview"
        var body = new Rect(gr.x + 10, gr.y + 34, gr.width - 20, gh - 44);
        if (body.height > 24)
        {
            var sk = new Color(1, 1, 1, 0.08f);
            D.Rect(new Rect(body.x, body.y, body.width * 0.42f, 8), sk, 2f);
            D.Rect(new Rect(body.x, body.y + 15, body.width * 0.68f, 8), sk, 2f);
            D.Rect(new Rect(body.x, body.y + 30, body.width * 0.55f, 8), sk, 2f);
            if (body.height > 58)
                D.Rect(new Rect(body.x, body.y + 46, body.width, body.height - 46), new Color(1, 1, 1, 0.045f), 3f);
        }
        // explicit hint: releasing here detaches the panel into a floating window
        if (_dragFloatHint)
        {
            float tw = Gui.TextWidth("Float", 10) + 14f;
            var pill = new Rect(gr.xMax - tw - 8, gr.y + 5, tw, 15);
            D.Rect(pill, new Color(0.16f, 0.46f, 0.36f, 0.92f), 3f);
            D.Border(pill, new Color(0.48f, 0.86f, 0.68f, 0.9f), 3f, 1f);
            Gui.LabelClipped(pill, "Float", new Color(0.9f, 1f, 0.95f, 1f), TextAlign.Center, 10);
            var hint = new Rect(gr.x + 8, gr.yMax - 20, gr.width - 16, 14);
            Gui.LabelClipped(hint, "Release to float", new Color(0.72f, 0.95f, 0.84f, 0.95f), TextAlign.Center, 9);
        }
        D.SetClip(prevClip);
    }

    static void DrawGuideGlyph(Rect cell, int zone, Color col)
    {
        var wr = new Rect(cell.center.x - 8f, cell.center.y - 6.5f, 16f, 13f);
        var inner = new Rect(wr.x + 2f, wr.y + 2f, wr.width - 4f, wr.height - 4f);
        switch (zone)
        {
            case 1: D.Rect(inner, col, 1.5f); break;
            case 2: D.Rect(new Rect(inner.x, inner.y, inner.width * 0.46f, inner.height), col, 1.5f); break;
            case 3: D.Rect(new Rect(inner.x + inner.width * 0.54f, inner.y, inner.width * 0.46f, inner.height), col, 1.5f); break;
            case 4: D.Rect(new Rect(inner.x, inner.y, inner.width, inner.height * 0.46f), col, 1.5f); break;
            case 5: D.Rect(new Rect(inner.x, inner.y + inner.height * 0.54f, inner.width, inner.height * 0.46f), col, 1.5f); break;
        }
        D.Border(wr, col, 2f, 1.3f);
    }

    void DrawGuide()
    {
        if (!_guideActive) return;
        int sel = _dropZone != 0 ? _dropZone : _guidePicked;
        var prevClip = D.Clip; D.SetClip(UIDrawList.InfiniteClip);
        foreach (var (c, r, z) in GuideCells)
        {
            var cr = GuideCellRect(_guideAnchor, c, r);
            bool active = z == sel;
            bool hov = cr.Contains(In.MousePos);
            D.Shadow(cr, 5, 4, new Color(0, 0, 0, 0.42f));
            Color bg = active ? Color.Hex(0x2F6FC0) : (hov ? Color.Hex(0x3E424A) : Color.Hex(0x2B2D31));
            D.Rect(cr, bg, 5f);
            D.Border(cr, active ? Color.Hex(0xA6CBFF) : (hov ? Color.Hex(0x767D88) : Color.Hex(0x4B5058)), 5f, 1.2f);
            DrawGuideGlyph(cr, z, active ? Color.white : Color.Hex(0xCDD2D9));
        }
        D.SetClip(prevClip);
    }

    void UpdateTabDrag(EditorApp app, Rect area)
    {
        // float resize in progress (independent from any drag)
        if (_floatResize != null)
        {
            if (!In.LeftDown) _floatResize = null;
            else
            {
                float w = MathF.Max(FloatMinW, In.MousePos.x - _floatResize.Rect.x + 2);
                float h = MathF.Max(FloatMinH, In.MousePos.y - _floatResize.Rect.y + 2);
                _floatResize.Rect.width = MathF.Min(w, MathF.Max(FloatMinW, area.xMax - _floatResize.Rect.x));
                _floatResize.Rect.height = MathF.Min(h, MathF.Max(FloatMinH, area.yMax - _floatResize.Rect.y));
            }
        }

        // floating window move in progress (dropping it over a dock panel docks it there)
        bool floatMoving = _floatDrag != null;
        if (floatMoving)
        {
            if (!In.LeftDown && !In.LeftReleased) { _floatDrag = null; floatMoving = false; _floatDragPast = false; }
            else if (In.LeftDown && !_dragActive)
            {
                if (Vector2.Distance(In.MousePos, _pressMouse) > 4f || _floatDragPast)
                {
                    _floatDragPast = true;
                    var f = _floatDrag;
                    f.Rect.x = Mathf.Clamp(In.MousePos.x - _floatGrab.x, area.x - f.Rect.width * 0.5f, area.xMax - 60f);
                    f.Rect.y = Mathf.Clamp(In.MousePos.y - _floatGrab.y, area.y - 4f, area.yMax - FloatTitleH);
                }
            }
        }

        // arm a drag from the currently pressed docked tab
        if (_candTab != null && !_dragActive && Root != null && _floatDrag == null)
        {
            if (In.LeftDown && Vector2.Distance(In.MousePos, _pressMouse) > 6f && _candSource != null)
            {
                _dragTab = _candTab; _dragSourceStack = _candSource; _dragSourceFloat = null; _dragActive = true;
                // dragging the tab of a maximized panel restores the dock layout so the panel can be dropped or floated
                if (_maximized != null) _maximized = null;
            }
            else if (!In.LeftDown && !In.LeftReleased) { _candTab = null; _candSource = null; }
        }

        bool dragging = _dragActive || (floatMoving && _floatDragPast && (In.LeftDown || In.LeftReleased));
        Stack hoverLeaf = dragging ? LeafAt(In.MousePos) : null;
        if (dragging && hoverLeaf != null)
        {
            // floating windows cover the docked panels underneath: hovering a float (other than the one being moved) is not a dock target
            var overFloat = FloatAt(In.MousePos);
            if (overFloat != null && !(floatMoving && ReferenceEquals(overFloat, _floatDrag))) hoverLeaf = null;
        }
        bool ownLeaf = _dragActive && hoverLeaf != null && ReferenceEquals(hoverLeaf, _dragSourceStack);

        // ---- Visual Studio style guide session over a target panel (never over the dragged tab's own stack: that area floats)
        _overStack = hoverLeaf; _dropStack = null; _dropZone = 0;
        if (!dragging)
        {
            _guideActive = false;
        }
        else
        {
            int btnZone = GuideButtonAt(In.MousePos);
            bool onGuideArea = _guideActive && GuideBounds.Contains(In.MousePos);
            bool onTarget = _guideActive && hoverLeaf == _guideTarget;

            if (_guideActive && !onTarget && !onGuideArea)
            {
                _guideActive = false;
            }
            if (!_guideActive && hoverLeaf != null && !ownLeaf)
            {
                _guideActive = true; _guideTarget = hoverLeaf;
                _guideAnchor = StartGuideAnchor(LeafRect(hoverLeaf));
                _guidePicked = ZoneOf(LeafRect(hoverLeaf), In.MousePos);
                if (_guidePicked == 0) _guidePicked = 1;
            }
            else if (_guideActive && !onGuideArea && hoverLeaf != null && hoverLeaf != _guideTarget)
            {
                // moved onto another panel -> re-anchor the guide there (never re-anchor while aiming at the compass buttons)
                _guideTarget = hoverLeaf;
                _guideAnchor = StartGuideAnchor(LeafRect(hoverLeaf));
                _guidePicked = ZoneOf(LeafRect(hoverLeaf), In.MousePos);
                if (_guidePicked == 0) _guidePicked = 1;
            }

            if (_guideActive && _guideTarget != null)
            {
                int zone = 0;
                if (btnZone != 0) zone = btnZone; // hovering one of the 5 compass buttons
                else if (hoverLeaf == _guideTarget)
                {
                    zone = ZoneOf(LeafRect(_guideTarget), In.MousePos);
                    if (zone == 0) zone = _guidePicked;
                }
                else if (onGuideArea) zone = _guidePicked; // in the gaps between buttons -> keep the last choice
                if (zone != 0) _guidePicked = zone;
                bool sameAsSource = _dragActive && ReferenceEquals(_guideTarget, _dragSourceStack);
                if (sameAsSource && zone == 1)
                {
                    _overStack = _guideTarget;
                }
                else
                {
                    _dropStack = _guideTarget; _dropZone = zone;
                }
            }
        }

        // a dragged tab released without a dock target becomes a floating window, unless the pointer is still on the source tab bar
        bool overOwnTabBar = false;
        if (_dragActive && ownLeaf)
        {
            var srcLeaf = LeafRect(hoverLeaf);
            overOwnTabBar = srcLeaf.width > 10 && In.MousePos.y <= srcLeaf.y + TabBarH + 2f;
        }
        _dragFloatHint = _dragActive && _dropStack == null && !overOwnTabBar;

        DrawTargetHighlight();
        if (_dragActive) DrawTabGhost(app);
        DrawGuide();

        // ---- release
        if (_dragActive && In.LeftReleased)
        {
            PerformTabDrop(app, area);
            _dragActive = false; _dragTab = null; _dragSourceStack = null; _dragSourceFloat = null; _candTab = null; _candSource = null; _dragFloatHint = false;
        }
        else if (_dragActive && !In.LeftDown)
        {
            _dragActive = false; _dragTab = null; _dragSourceStack = null; _dragSourceFloat = null; _dragFloatHint = false;
        }
        if (floatMoving && In.LeftReleased)
        {
            if (_floatDrag != null && _dropStack != null && _dropZone != 0) DockFloatInto(_floatDrag, _dropStack, _dropZone);
            _floatDrag = null; _floatDragPast = false;
        }
        if (In.LeftReleased) { _dropStack = null; _dropZone = 0; _overStack = null; _guideActive = false; _dragFloatHint = false; }
    }

    void DrawZoneArrow(Vector2 c, int zone, Color col)
    {
        float s = 6f;
        switch (zone)
        {
            case 2: D.Triangle(new Vector2(c.x - s, c.y), new Vector2(c.x + s * 0.6f, c.y - s), new Vector2(c.x + s * 0.6f, c.y + s), col); break;
            case 3: D.Triangle(new Vector2(c.x + s, c.y), new Vector2(c.x - s * 0.6f, c.y - s), new Vector2(c.x - s * 0.6f, c.y + s), col); break;
            case 4: D.Triangle(new Vector2(c.x, c.y - s), new Vector2(c.x - s, c.y + s * 0.6f), new Vector2(c.x + s, c.y + s * 0.6f), col); break;
            case 5: D.Triangle(new Vector2(c.x, c.y + s), new Vector2(c.x - s, c.y - s * 0.6f), new Vector2(c.x + s, c.y - s * 0.6f), col); break;
        }
    }

    /// <summary>Removes the dragged tab from its source (dock stack or float) and returns a fresh stack to insert, or null when it simply moved.</summary>
    Stack DetachDraggedTab(EditorApp app)
    {
        string tab = _dragTab;
        if (tab == null) return null;
        var ns = new Stack(); ns.Tabs.Add(tab); ns.Active = tab;
        if (_dragSourceFloat != null)
        {
            var f = _dragSourceFloat;
            f.Stack.Tabs.Remove(tab);
            if (f.Stack.Active == tab) f.Stack.Active = f.Stack.Tabs.FirstOrDefault();
            if (f.Stack.Tabs.Count == 0) Floats.Remove(f);
            return ns;
        }
        if (_dragSourceStack != null)
        {
            bool wasActive = _dragSourceStack.Active == tab;
            _dragSourceStack.Tabs.Remove(tab);
            if (wasActive) _dragSourceStack.Active = _dragSourceStack.Tabs.FirstOrDefault();
            if (_dragSourceStack.Tabs.Count == 0 && Root != null) CollapseStack(_dragSourceStack);
            return ns;
        }
        return ns;
    }

    void PerformTabDrop(EditorApp app, Rect area)
    {
        if (_dragTab == null) return;
        if (_dropStack != null && _dropZone != 0)
        {
            var target = _dropStack; int zone = _dropZone; string tab = _dragTab;
            var newStack = DetachDraggedTab(app);
            if (newStack == null) return;
            if (zone == 1)
            {
                target.Tabs.Add(tab); target.Active = tab;
            }
            else
            {
                InsertSplit(target, newStack, zone);
            }
            return;
        }
        if (_dragSourceFloat != null) return;
        // No dock target. Dropping on the source stack's own tab bar cancels the drag (small accidental wiggle);
        // dropping over the source panel's content, the toolbar / margins or outside the dock area tears the panel off.
        Rect srcLeaf = _dragSourceStack != null ? LeafRect(_dragSourceStack) : default;
        if (_dragSourceStack != null && _overStack == _dragSourceStack && srcLeaf.width > 10 && In.MousePos.y <= srcLeaf.y + TabBarH + 2f) return;
        var ns = DetachDraggedTab(app);
        if (ns != null)
            Floats.Add(new Float { Stack = ns, Rect = DefaultFloatRect(In.MousePos, area, srcLeaf) });
    }

    /// <summary>Default geometry of a torn-off / floated panel window anchored at the cursor (sized from the source region when available).</summary>
    static Rect DefaultFloatRect(Vector2 mouse, Rect area, Rect srcLeaf)
    {
        float w = srcLeaf.width > 10 ? Mathf.Clamp(srcLeaf.width * 0.72f, 420f, 660f) : 480f;
        float h = srcLeaf.height > 10 ? Mathf.Clamp(srcLeaf.height * 0.72f, 280f, 480f) : 340f;
        if (area.width > 100)
        {
            w = MathF.Min(w, MathF.Max(FloatMinW, area.width - 16f));
            h = MathF.Min(h, MathF.Max(FloatMinH, area.height - 16f));
        }
        float x = Mathf.Clamp(mouse.x - w * 0.42f, area.x + 8, MathF.Max(area.x + 8, area.xMax - w - 8));
        float y = Mathf.Clamp(mouse.y - 14f, area.y + 4, MathF.Max(area.y + 4, area.yMax - h - 8));
        return new Rect(x, y, w, h);
    }

    /// <summary>Detaches a docked panel into a floating window near <paramref name="at"/> (used by the tab menu "Float" and automated tests).</summary>
    public void FloatPanel(string tab, Vector2 at)
    {
        if (!IsValidPanel(tab) || !ContainsPanel(tab)) return;
        if (FindFloat(tab) != null) { Activate(tab); return; }
        if (Root == null || !FindStack(Root, tab, out var st)) return;
        Rect area = DockArea.width > 10 ? DockArea : new Rect(0, 0, 1600, 900);
        ComputeLayout(area);
        Rect src = LeafRect(st);
        if (_maximized == tab) _maximized = null;
        var ns = new Stack(); ns.Tabs.Add(tab); ns.Active = tab;
        bool wasActive = st.Active == tab;
        st.Tabs.Remove(tab);
        if (wasActive) st.Active = st.Tabs.FirstOrDefault();
        if (st.Tabs.Count == 0) CollapseStack(st);
        Floats.Add(new Float { Stack = ns, Rect = DefaultFloatRect(at, area, src) });
        _dragActive = false; _candTab = null; _candSource = null; _dragTab = null; _dragSourceStack = null; _dragFloatHint = false;
    }

    /// <summary>Docks a floating panel back into the main dock tree (tab menu "Dock" / double-click its title bar).</summary>
    public void DockFloat(string tab)
    {
        var f = FindFloat(tab);
        if (f == null) return;
        f.Stack.Active = tab;
        DockFloatBack(f);
    }

    /// <summary>Right-click menu of a docked / floating tab: Float or Dock, Maximize / Restore, Close.</summary>
    void OpenTabMenu(string tab, bool floating, Vector2 at)
    {
        Gui.OpenPopup("dock-tab-menu", new Rect(at.x, at.y, 1, 1), 156, pr =>
        {
            _tabMenuRects.Clear();
            var items = new List<(string label, string id, Action act)>();
            if (!floating) items.Add(("Float", "dockmenu/float", () => FloatPanel(tab, at)));
            else items.Add(("Dock", "dockmenu/dock", () => DockFloat(tab)));
            if (!floating)
            {
                bool max = _maximized == tab;
                items.Add((max ? "Restore" : "Maximize", "dockmenu/max", () => { if (_maximized == tab) _maximized = null; else Maximize(tab); }));
            }
            items.Add(("Close", "dockmenu/close", () => ClosePanel(tab)));
            float h = items.Count * 23 + 8;
            var bg = new Rect(pr.x, pr.y, pr.width, h);
            D.Shadow(bg, 3, 6, new Color(0, 0, 0, 0.4f));
            D.Rect(bg, Color.Hex(0x383838));
            D.Border(bg, Theme.Border, 3f, 1f);
            for (int i = 0; i < items.Count; i++)
            {
                var row = new Rect(bg.x + 2, bg.y + 4 + i * 23, bg.width - 4, 22);
                _tabMenuRects[items[i].id] = row;
                bool rh = Gui.Hover(row);
                if (rh) D.Rect(row, Theme.Selection, 2f);
                Gui.Label(new Rect(row.x + 8, row.y, row.width - 10, row.height), items[i].label, rh ? Theme.SelectionText : Theme.Text);
                if (rh && In.LeftPressed) { Gui.Pressed(row); items[i].act(); Gui.RequestPopupClose(); }
            }
        }, 4 * 23 + 8);
    }

    /// <summary>Docks a floating window into a target stack (centre = add as tab, edges = split on that side).</summary>
    void DockFloatInto(Float fl, Stack target, int zone)
    {
        if (fl == null || target == null) return;
        string tab = fl.Stack.Active ?? fl.Stack.Tabs.FirstOrDefault();
        if (tab == null) return;
        fl.Stack.Tabs.Remove(tab);
        if (fl.Stack.Tabs.Count == 0) Floats.Remove(fl);
        else if (fl.Stack.Active == tab) fl.Stack.Active = fl.Stack.Tabs[0];
        if (zone == 1)
        {
            target.Tabs.Add(tab); target.Active = tab;
        }
        else
        {
            var ns = new Stack(); ns.Tabs.Add(tab); ns.Active = tab;
            InsertSplit(target, ns, zone);
        }
    }

    void InsertSplit(Stack target, Stack newStack, int zone)
    {
        var parent = target.Parent;
        Node subRoot = target;
        Split sp;
        if (zone == 2) sp = MakeSplit(true, 0.5f, newStack, subRoot);       // new stack on the left half
        else if (zone == 3) sp = MakeSplit(true, 0.5f, subRoot, newStack);  // right half
        else if (zone == 4) sp = MakeSplit(false, 0.5f, newStack, subRoot); // top half
        else sp = MakeSplit(false, 0.5f, subRoot, newStack);                // bottom half
        sp.Parent = parent;
        if (parent == null) { Root = sp; return; }
        if (ReferenceEquals(parent.A, subRoot)) parent.A = sp; else parent.B = sp;
        subRoot.Parent = sp;
    }

    // ================================================================== floating windows
    void DrawFloat(EditorApp app, Float fl, Rect area)
    {
        var r = fl.Rect;
        r.width = MathF.Max(FloatMinW, r.width); r.height = MathF.Max(FloatMinH, r.height);
        fl.Rect = r;
        D.Shadow(r, 5, 9, new Color(0, 0, 0, 0.45f));
        D.Rect(r, Theme.BgPanel, 4f);
        D.Border(r, Theme.Border, 4f, 1f);
        var title = new Rect(r.x + 1, r.y + 1, r.width - 2, FloatTitleH - 1);
        D.Rect(title, Theme.BgTabBar, 3f);
        string active = fl.Stack.Active;
        if (string.IsNullOrEmpty(active) || !fl.Stack.Tabs.Contains(active)) { active = fl.Stack.Tabs.FirstOrDefault(); fl.Stack.Active = active; }
        if (active == null) return;
        // floating windows host one tab group; draw all tabs like a normal tab bar
        float x = title.x + 2;
        bool overAnyTab = false;
        foreach (var tab in fl.Stack.Tabs.ToArray())
        {
            bool act = fl.Stack.Active == tab;
            float w = MathF.Max(66, Gui.TextWidth(TitleOf(tab)) + 26);
            var tr = new Rect(x, title.y, w, FloatTitleH - 1);
            if (tr.Contains(In.MousePos)) overAnyTab = true;
            bool hover = Gui.Hover(tr);
            if (act) { D.Rect(tr, Theme.BgTabActive); D.Rect(new Rect(tr.x, tr.y, tr.width, 2), PanelAccent(tab)); }
            else if (hover) D.Rect(tr, Theme.BgTabHover);
            Gui.LabelClipped(new Rect(tr.x + 10, tr.y, tr.width - 12, tr.height), TitleOf(tab), act ? Theme.TextBright : Theme.Text, TextAlign.Left, 12);
            if (hover && In.RightPressed && !Gui.PopupOpen && !Gui.InPopup)
            {
                fl.Stack.Active = tab;
                OpenTabMenu(tab, true, In.MousePos);
            }
            if (hover && In.LeftPressed)
            {
                fl.Stack.Active = tab;
                Floats.Remove(fl); Floats.Add(fl);
                _floatDrag = fl; _pressMouse = In.MousePos; _floatGrab = In.MousePos - new Vector2(r.x, r.y);
                if (In.DoubleClick) { DockFloatBack(fl); return; }
                Gui.Pressed(tr);
            }
            x += w + 1;
        }
        // right-click on the empty part of the title bar: Dock / Close for the active tab
        if (!overAnyTab && Gui.Hover(title) && In.RightPressed && !Gui.PopupOpen && !Gui.InPopup)
            OpenTabMenu(active, true, In.MousePos);
        var closeR = new Rect(r.xMax - 22, r.y + 3, 17, 17);
        bool ch = Gui.Hover(closeR);
        if (ch) D.Rect(closeR, new Color(1, 1, 1, 0.15f), 3f);
        Icons.Close(new Rect(closeR.x + 3, closeR.y + 3, 11, 11), ch ? Theme.TextBright : Theme.TextDim);
        if (ch && In.LeftPressed) { Gui.Pressed(closeR); ClosePanel(active); return; }
        // dock-back button: snaps the floating window back into the main layout
        var dockR = new Rect(r.xMax - 42, r.y + 3, 17, 17);
        bool dh = Gui.Hover(dockR);
        if (dh) D.Rect(dockR, new Color(1, 1, 1, 0.15f), 3f);
        {
            Color dc = dh ? Theme.TextBright : Theme.TextDim;
            D.Border(new Rect(dockR.x + 3, dockR.y + 4.5f, 11, 9), dc, 2f, 1.2f);
            D.Rect(new Rect(dockR.x + 5.5f, dockR.y + 2.5f, 6, 4), dc, 1f);
        }
        if (dh && In.LeftPressed) { Gui.Pressed(dockR); DockFloatBack(fl); return; }

        // drag by any empty part of the title bar; double-click the title bar docks the panel back
        if (Gui.Hover(title) && In.LeftPressed && _floatResize == null)
        {
            Floats.Remove(fl); Floats.Add(fl);
            _floatDrag = fl; _pressMouse = In.MousePos; _floatGrab = In.MousePos - new Vector2(r.x, r.y);
        }
        if (Gui.Hover(title) && In.DoubleClick && !Gui.InPopup)
        {
            DockFloatBack(fl);
            return;
        }

        var content = new Rect(r.x + 1, r.y + FloatTitleH, r.width - 2, r.height - FloatTitleH - 1);
        Panels.DrawPanel(app, active, content);

        // resize grip (bottom-right)
        var grip = new Rect(r.xMax - 15, r.yMax - 15, 14, 14);
        for (int i = 0; i < 3; i++)
        {
            float o = i * 4f;
            D.Line(new Vector2(grip.xMax - 2 - o, grip.yMax - 2), new Vector2(grip.xMax - 2, grip.yMax - 2 - o), 1.4f, new Color(1, 1, 1, 0.45f));
        }
        if (Gui.HoverRaw(grip) && In.LeftPressed && _floatResize == null)
        {
            _floatResize = fl; Gui.Pressed(grip);
        }
    }

    /// <summary>Double-click on a floating title docks it back into the main tree as a tab.</summary>
    void DockFloatBack(Float fl)
    {
        string tab = fl.Stack.Active;
        if (tab == null) return;
        var ns = new Stack(); ns.Tabs.Add(tab); ns.Active = tab;
        fl.Stack.Tabs.Remove(tab);
        if (fl.Stack.Tabs.Count == 0) Floats.Remove(fl);
        if (Root == null) { Root = ns; return; }
        ComputeLayout(DockArea.width > 10 ? DockArea : new Rect(0, 0, 1600, 900));
        Stack target = null;
        var defTree = BuildDefaultTree();
        if (FindStack(defTree, tab, out var defStack))
        {
            var sibs = defStack.Tabs.Where(t => t != tab).ToList();
            foreach (var (stack, _) in _leaves) if (stack.Tabs.Any(t => sibs.Contains(t))) { target = stack; break; }
        }
        if (target == null) target = BottomRightLeaf();
        if (target != null) { target.Tabs.Add(tab); target.Active = tab; }
        else Root = ns;
    }

    // ================================================================== persistence
    public JsonObject Save()
    {
        var o = new JsonObject { ["root"] = SaveNode(Root) };
        var fa = new JsonArray();
        foreach (var f in Floats)
        {
            var fj = new JsonObject { ["x"] = f.Rect.x, ["y"] = f.Rect.y, ["w"] = f.Rect.width, ["h"] = f.Rect.height, ["active"] = f.Stack.Active ?? "" };
            var ta = new JsonArray(); foreach (var t in f.Stack.Tabs) ta.Add(t);
            fj["tabs"] = ta;
            fa.Add(fj);
        }
        o["floats"] = fa;
        if (_lastPlace.Count > 0)
        {
            var lp = new JsonObject();
            foreach (var kv in _lastPlace)
            {
                var p = kv.Value;
                var po = new JsonObject { ["floating"] = p.Floating, ["solo"] = p.Solo };
                var ta = new JsonArray(); foreach (var t in p.Tabs) ta.Add(t); po["tabs"] = ta;
                if (p.Floating) { po["x"] = p.FloatRect.x; po["y"] = p.FloatRect.y; po["w"] = p.FloatRect.width; po["h"] = p.FloatRect.height; }
                else if (p.Solo) { po["dir"] = p.SplitHorizontal ? "h" : "v"; po["ratio"] = p.SplitRatio; po["wasA"] = p.WasA; }
                else po["index"] = p.Index;
                lp[kv.Key] = po;
            }
            o["lastPlace"] = lp;
        }
        return o;
    }

    static JsonNode SaveNode(Node n)
    {
        if (n is Stack st)
        {
            var o = new JsonObject { ["type"] = "stack", ["active"] = st.Active ?? "" };
            var ta = new JsonArray(); foreach (var t in st.Tabs) ta.Add(t);
            o["tabs"] = ta;
            return o;
        }
        var sp = (Split)n;
        return new JsonObject
        {
            ["type"] = "split", ["dir"] = sp.Horizontal ? "h" : "v", ["ratio"] = sp.Ratio,
            ["a"] = SaveNode(sp.A), ["b"] = SaveNode(sp.B)
        };
    }

    public bool Load(JsonObject o)
    {
        try
        {
            if (o == null || o["root"] == null) return false;
            var root = ParseNode(o["root"] as JsonObject);
            if (root == null) return false;
            var floats = new List<Float>();
            if (o["floats"] is JsonArray fa)
            {
                foreach (var fj in fa)
                {
                    if (fj is not JsonObject fjo) continue;
                    var st = new Stack();
                    if (fjo["tabs"] is JsonArray ta) foreach (var t in ta) { var id = (string)t; if (IsValidPanel(id) && !st.Tabs.Contains(id)) st.Tabs.Add(id); }
                    if (st.Tabs.Count == 0) continue;
                    st.Active = (string)fjo["active"] ?? st.Tabs[0];
                    if (!st.Tabs.Contains(st.Active)) st.Active = st.Tabs[0];
                    floats.Add(new Float { Stack = st, Rect = new Rect((float)fjo["x"], (float)fjo["y"], MathF.Max(FloatMinW, (float)fjo["w"]), MathF.Max(FloatMinH, (float)fjo["h"])) });
                }
            }
            // ensure no duplicate panel ids across tree & floats
            var seen = new HashSet<string>();
            DedupTree(root, seen, floats);
            if (root == null && floats.Count == 0) return false;
            Root = root; Floats.Clear(); Floats.AddRange(floats);
            _lastPlace.Clear();
            if (o["lastPlace"] is JsonObject lpo)
            {
                foreach (var kv in lpo)
                {
                    if (!IsValidPanel(kv.Key) || kv.Value is not JsonObject po) continue;
                    var p = new PanelPlace { Floating = (bool?)po["floating"] ?? false, Solo = (bool?)po["solo"] ?? false };
                    if (po["tabs"] is JsonArray lta) p.Tabs = lta.Select(t => (string)t).Where(t => !string.IsNullOrEmpty(t)).ToArray();
                    if (p.Floating) p.FloatRect = new Rect((float)po["x"], (float)po["y"], (float)po["w"], (float)po["h"]);
                    else if (p.Solo) { p.SplitHorizontal = ((string)po["dir"] ?? "h") == "h"; p.SplitRatio = po["ratio"] != null ? (float)po["ratio"] : 0.5f; p.WasA = (bool?)po["wasA"] ?? false; }
                    else p.Index = po["index"] != null ? (int)po["index"] : 0;
                    _lastPlace[kv.Key] = p;
                }
            }
            return true;
        }
        catch { return false; }
    }

    static Node ParseNode(JsonObject o)
    {
        if (o == null) return null;
        string type = (string)o["type"] ?? "";
        if (type == "stack")
        {
            var st = new Stack();
            if (o["tabs"] is JsonArray ta) foreach (var t in ta) { var id = (string)t; if (IsValidPanel(id) && !st.Tabs.Contains(id)) st.Tabs.Add(id); }
            if (st.Tabs.Count == 0) return null;
            st.Active = (string)o["active"] ?? st.Tabs[0];
            if (!st.Tabs.Contains(st.Active)) st.Active = st.Tabs[0];
            return st;
        }
        if (type == "split")
        {
            var a = ParseNode(o["a"] as JsonObject);
            var b = ParseNode(o["b"] as JsonObject);
            if (a == null) return b;
            if (b == null) return a;
            return MakeSplit(((string)o["dir"] ?? "h") == "h", Mathf.Clamp((float)o["ratio"], 0.08f, 0.92f), a, b);
        }
        return null;
    }

    static void DedupTree(Node n, HashSet<string> seen, List<Float> floats)
    {
        void Prune(Node node, Node parent, bool isA)
        {
            if (node == null) return;
            if (node is Stack st)
            {
                for (int i = st.Tabs.Count - 1; i >= 0; i--) if (!seen.Add(st.Tabs[i])) st.Tabs.RemoveAt(i);
                if (st.Active == null || !st.Tabs.Contains(st.Active)) st.Active = st.Tabs.FirstOrDefault();
                if (st.Tabs.Count == 0)
                {
                    if (parent == null) return;
                    Node sib = isA ? ((Split)parent).B : ((Split)parent).A;
                    if (isA) ((Split)parent).A = sib; else ((Split)parent).B = sib;
                }
                return;
            }
            var sp = (Split)node;
            Prune(sp.A, sp, true);
            Prune(sp.B, sp, false);
        }
        Prune(n, null, true);
        foreach (var f in floats)
        {
            for (int i = f.Stack.Tabs.Count - 1; i >= 0; i--) if (!seen.Add(f.Stack.Tabs[i])) f.Stack.Tabs.RemoveAt(i);
            if (f.Stack.Active == null || !f.Stack.Tabs.Contains(f.Stack.Active)) f.Stack.Active = f.Stack.Tabs.FirstOrDefault();
        }
        floats.RemoveAll(f => f.Stack.Tabs.Count == 0);
    }

    // ================================================================== geometry helpers (used by automated tests)
    /// <summary>Center of one of the 5 compass buttons (1 center, 2 left, 3 right, 4 top, 5 bottom) while a drop guide is visible.</summary>
    public bool TryGetGuideButtonCenter(int zone, out Vector2 center)
    {
        center = default;
        if (!_guideActive) return false;
        foreach (var (c, r, z) in GuideCells)
            if (z == zone) { var cr = GuideCellRect(_guideAnchor, c, r); center = new Vector2(cr.center.x, cr.center.y); return true; }
        return false;
    }
    public bool GuideVisible => _guideActive;

    public int SplitterCount => _splitters.Count;
    public Rect GetSplitterHandle(int i) => _splitters[i].handle;
    public Rect GetSplitterArea(int i) => _splitters[i].area;

    public bool GetLeafRectOfTab(string id, out Rect rect)
    {
        rect = default;
        foreach (var (stack, r) in _leaves) if (stack.Tabs.Contains(id)) { rect = r; return true; }
        foreach (var f in Floats) if (f.Stack.Tabs.Contains(id)) { rect = f.Rect; return true; }
        return false;
    }

    /// <summary>Screen rect of the tab header of a panel (docked, floating or currently maximized).</summary>
    public bool GetTabRect(string id, out Rect tabRect)
    {
        tabRect = default;
        // maximized stack: its tab strip is painted across the whole dock area
        if (_maximized != null && Root != null && FindStack(Root, _maximized, out var mst) && mst.Tabs.Contains(id))
        {
            var ar = DockArea;
            float mx = ar.x + 2;
            foreach (var tab in mst.Tabs)
            {
                float w = MathF.Max(66f, Gui.TextWidth(TitleOf(tab), 12) + 30f);
                var tr = new Rect(mx, ar.y, MathF.Min(w, MathF.Max(40f, ar.xMax - mx)), TabBarH - 1);
                if (tab == id) { tabRect = tr; return true; }
                mx += tr.width + 1;
            }
        }
        foreach (var (stack, r) in _leaves)
        {
            if (!stack.Tabs.Contains(id)) continue;
            float x = r.x + 2;
            foreach (var tab in stack.Tabs)
            {
                float w = MathF.Max(66f, Gui.TextWidth(TitleOf(tab), 12) + 30f);
                var tr = new Rect(x, r.y, MathF.Min(w, MathF.Max(40f, r.xMax - x)), TabBarH - 1);
                if (tab == id) { tabRect = tr; return true; }
                x += tr.width + 1;
            }
        }
        foreach (var f in Floats)
        {
            if (!f.Stack.Tabs.Contains(id)) continue;
            float x = f.Rect.x + 3;
            foreach (var tab in f.Stack.Tabs)
            {
                float w = MathF.Max(66, Gui.TextWidth(TitleOf(tab), 12) + 26);
                var tr = new Rect(x, f.Rect.y + 1, w, FloatTitleH - 1);
                if (tab == id) { tabRect = tr; return true; }
                x += w + 1;
            }
        }
        return false;
    }

    public bool SameStack(string a, string b)
    {
        if (Root != null)
        {
            Stack sa = null, sb = null;
            if (FindStack(Root, a, out sa) && FindStack(Root, b, out sb)) return ReferenceEquals(sa, sb);
        }
        foreach (var f in Floats) if (f.Stack.Tabs.Contains(a) && f.Stack.Tabs.Contains(b)) return true;
        return false;
    }

    /// <summary>Serializes the layout for structural comparison in tests.</summary>
    public string Describe()
    {
        var sb = new System.Text.StringBuilder();
        DescribeNode(Root, sb);
        foreach (var f in Floats) { sb.Append("FLOAT["); sb.Append(string.Join(",", f.Stack.Tabs)); sb.Append("]"); }
        return sb.ToString();

        void DescribeNode(Node n, System.Text.StringBuilder b)
        {
            if (n == null) { b.Append("null"); return; }
            if (n is Stack st) { b.Append("("); b.Append(string.Join(",", st.Tabs)); b.Append(")"); return; }
            var sp = (Split)n;
            b.Append(sp.Horizontal ? "H[" : "V[");
            DescribeNode(sp.A, b); b.Append("|"); DescribeNode(sp.B, b);
            b.Append("]");
        }
    }
}
