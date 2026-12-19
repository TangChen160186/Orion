using System.Globalization;
using Orion.Assets;
using Orion.UI;

namespace Orion.Editor;

/// <summary>Godot VisualShader-style Shader Graph editor: stage tabs (Fragment / Vertex / Light), blackboard of exposed properties,
/// node canvas (multi-select, marquee box selection, clipboard shortcuts, port wiring, pan / zoom), contextual inspector
/// and a live preview of the generated WGSL code.</summary>
public static partial class Panels
{
    // ------------------------------------------------------------------ test probes
    static readonly Dictionary<int, Rect> _sgNodeRects = new();
    static readonly Dictionary<string, Rect> _sgPortRects = new();
    static readonly Dictionary<string, Rect> _sgPropertyRects = new();
    static readonly Dictionary<string, Rect> _sgAddMenuRects = new();
    static readonly Dictionary<string, Rect> _sgFields = new();
    static readonly Dictionary<string, Rect> _sgStageRects = new();
    static Rect _sgCanvasRect, _sgCodeRect;

    public static bool TryGetGraphNodeRect(int nodeId, out Rect rect) { rect = default; return _sgNodeRects.TryGetValue(nodeId, out rect) && rect.width > 0; }
    public static bool TryGetGraphPortRect(int nodeId, bool output, int port, out Rect rect)
    {
        rect = default;
        return _sgPortRects.TryGetValue(nodeId + "|" + (output ? 1 : 0) + "|" + port, out rect) && rect.width > 0;
    }
    public static bool TryGetGraphPropertyRect(string name, out Rect rect)
    {
        rect = default;
        return name != null && _sgPropertyRects.TryGetValue(name, out rect) && rect.width > 0;
    }
    public static bool TryGetGraphAddMenuItemRect(string nodeType, out Rect rect)
    {
        rect = default;
        return nodeType != null && _sgAddMenuRects.TryGetValue(nodeType, out rect) && rect.width > 0;
    }
    public static bool TryGetGraphCanvasRect(out Rect rect) { rect = _sgCanvasRect; return rect.width > 0; }
    public static bool TryGetGraphCodeRect(out Rect rect) { rect = _sgCodeRect; return rect.width > 0 && rect.height > 0; }
    /// <summary>Screen rect of a stage tab ("fragment" / "vertex") in the graph toolbar as drawn on the last frame.</summary>
    public static bool TryGetGraphStageRect(string stage, out Rect rect)
    {
        rect = default;
        return stage != null && _sgStageRects.TryGetValue(ShaderStages.Normalize(stage), out rect) && rect.width > 0;
    }
    /// <summary>Screen rect of an editable field of the Graph Inspector sidebar (e.g. "sg/param-value", "sg/prop-float", "sg/prop-name").</summary>
    public static bool TryGetGraphFieldRect(string id, out Rect rect) { rect = default; return id != null && _sgFields.TryGetValue(id, out rect) && rect.width > 0; }

    // ------------------------------------------------------------------ interaction state
    static int _sgDragNode = -1;
    static bool _sgDragMoved;
    static Vector2 _sgDragStartWorld;
    static readonly Dictionary<int, (float x, float y)> _sgDragOrig = new();
    static bool _sgWireDrag;
    static int _sgWireFrom = -1, _sgWirePort = -1;
    static bool _sgPanning;
    static Vector2 _sgPanStart;
    static float _sgPanX0, _sgPanY0;
    static bool _sgMarquee, _sgMarqueeAdd, _sgMarqueeMoved;
    static Vector2 _sgMarqueeStart;
    static bool _sgFrameSelectedReq;
    static string _sgAddSearch = "";
    static bool _sgCodeFocusPending = true;
    static string _sgCodeLastStage = "", _sgCodeLastGuid = "";
    static string _sgLastStage = "", _sgLastGraph = "";

    struct SgNodeLayout
    {
        public Rect R;
        public float HeaderH, RowH, PadTop, PortR, Zoom, K;
        public ShaderNode Node;
        public ShaderNodeDef Def;
    }
    static readonly Dictionary<int, SgNodeLayout> _sgLayouts = new();

    static bool SgInStage(ShaderNode n, string stage) => n != null && ShaderStages.Normalize(n.Stage) == stage;
    static List<ShaderNode> SgStageNodes(ShaderGraphData g, string stage) => g.Nodes.Where(n => SgInStage(n, stage)).ToList();
    static List<ShaderEdge> SgStageEdges(ShaderGraphData g, string stage)
    {
        var list = new List<ShaderEdge>();
        foreach (var e in g.Edges)
        {
            var f = g.FindNode(e.From); var t = g.FindNode(e.To);
            if (f != null && t != null && SgInStage(f, stage) && SgInStage(t, stage)) list.Add(e);
        }
        return list;
    }

    static Vector2 SgToScreen(EditorApp app, Rect canvas, Vector2 w)
        => new(canvas.center.x + (w.x - app.GraphPanX) * app.GraphZoom, canvas.center.y + (w.y - app.GraphPanY) * app.GraphZoom);
    static Vector2 SgToWorld(EditorApp app, Rect canvas, Vector2 s)
        => new(app.GraphPanX + (s.x - canvas.center.x) / MathF.Max(0.01f, app.GraphZoom), app.GraphPanY + (s.y - canvas.center.y) / MathF.Max(0.01f, app.GraphZoom));

    static Vector2 SgInPort(in SgNodeLayout l, int i)
        => new(l.R.x, l.R.y + l.HeaderH + l.PadTop + i * l.RowH + l.RowH * 0.5f);
    static Vector2 SgOutPort(in SgNodeLayout l, int i)
        => new(l.R.xMax, l.R.y + l.HeaderH + l.PadTop + i * l.RowH + l.RowH * 0.5f);

    static (float w, float h, float headerH, float rowH, float padTop, float k) SgNodeSize(ShaderGraphData graph, ShaderNode node)
    {
        var def = ShaderGraphLibrary.GetDef(node.Type);
        float k = MathF.Max(1f, Gui.TextScale);
        float rowH = 18f * k, headerH = 24f * k, padTop = 4f * k;
        if (def == null) return (140f * k, 48f * k, headerH, rowH, padTop, k);
        float titleW = Gui.TextWidth(ShaderGraphLibrary.NodeTitle(graph, node), 12) + 24f;
        float inW = 0f, outW = 0f;
        foreach (var p in def.Inputs) inW = MathF.Max(inW, Gui.TextWidth(p.Name, 11) + 18f);
        foreach (var p in def.Outputs) outW = MathF.Max(outW, Gui.TextWidth(p.Name, 11) + 18f);
        float w = MathF.Max(138f * k, MathF.Max(titleW, inW + outW + 26f));
        w = MathF.Min(w, 280f * k);
        int rows = Math.Max(1, Math.Max(def.Inputs.Length, def.Outputs.Length));
        float h = headerH + rows * rowH + 10f * k;
        return (w, h, headerH, rowH, padTop, k);
    }

    static void SgComputeLayouts(EditorApp app, Rect canvas, List<ShaderNode> nodes)
    {
        _sgLayouts.Clear();
        var g = app.GraphData; if (g == null) return;
        float zoom = app.GraphZoom;
        float portR = MathF.Min(5.6f, MathF.Max(3.4f, 4.4f * zoom));
        foreach (var n in nodes)
        {
            var (w, h, headerH, rowH, padTop, kk) = SgNodeSize(g, n);
            Vector2 s = SgToScreen(app, canvas, new Vector2(n.X, n.Y));
            _sgLayouts[n.Id] = new SgNodeLayout
            {
                R = new Rect(s.x, s.y, w * zoom, h * zoom),
                HeaderH = headerH * zoom, RowH = rowH * zoom, PadTop = padTop * zoom, PortR = portR, Zoom = zoom, K = kk,
                Node = n, Def = ShaderGraphLibrary.GetDef(n.Type),
            };
        }
    }

    static void SgFrameNodes(EditorApp app, Rect canvas, IList<ShaderNode> nodes)
    {
        var g = app.GraphData;
        if (g == null || nodes == null || nodes.Count == 0) { app.GraphZoom = 1f; app.GraphPanX = 0; app.GraphPanY = 0; return; }
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var n in nodes)
        {
            var (w, h, _, _, _, _) = SgNodeSize(g, n);
            minX = MathF.Min(minX, n.X); minY = MathF.Min(minY, n.Y);
            maxX = MathF.Max(maxX, n.X + w); maxY = MathF.Max(maxY, n.Y + h);
        }
        float bw = MathF.Max(1f, maxX - minX), bh = MathF.Max(1f, maxY - minY);
        float zoom = MathF.Min((canvas.width - 56f) / bw, (canvas.height - 56f) / bh);
        zoom = Mathf.Clamp(zoom, 0.6f, 1.0f);
        app.GraphZoom = zoom;
        app.GraphPanX = (minX + maxX) * 0.5f;
        app.GraphPanY = (minY + maxY) * 0.5f;
    }

    static void SgWrapLabel(Rect r, string text, Color color, int size, float lineH)
    {
        if (string.IsNullOrEmpty(text)) return;
        float maxW = MathF.Max(20f, r.width - 4f);
        var words = text.Split(' ');
        string line = "";
        float y = r.y;
        foreach (var w in words)
        {
            string cand = line.Length == 0 ? w : line + " " + w;
            if (Gui.TextWidth(cand, size) > maxW && line.Length > 0)
            {
                Gui.LabelClipped(new Rect(r.x + 2, y, maxW, lineH), line, color, TextAlign.Left, size);
                y += lineH;
                if (y > r.yMax - lineH * 0.5f) return;
                line = w;
            }
            else line = cand;
        }
        if (line.Length > 0) Gui.LabelClipped(new Rect(r.x + 2, y, maxW, lineH), line, color, TextAlign.Left, size);
    }

    static void SgAddProperty(EditorApp app)
    {
        var g = app.GraphData; if (g == null) return;
        string name = g.UniquePropertyName("_NewProperty");
        var p = new ShaderProperty { Name = name, Display = ShaderGraphLibrary.PrettyName(name), Type = "Float", Float = 0.5f, Min = 0f, Max = 1f };
        g.Properties.Add(p);
        app.SelectGraphProperty(name);
        app.MarkGraphDirty();
    }

    static bool SgValidPropertyName(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (char c in s) if (!(char.IsLetterOrDigit(c) || c == '_')) return false;
        return true;
    }

    static bool SgRenameProperty(ShaderGraphData g, ShaderProperty p, string newName)
    {
        newName = (newName ?? "").Trim();
        if (newName == p.Name) return true;
        if (newName.Length == 0) return false;
        if (!char.IsLetter(newName[0]) && newName[0] != '_') newName = "_" + newName;
        if (!SgValidPropertyName(newName) || g.FindProperty(newName) != null) return false;
        string old = p.Name;
        foreach (var n in g.Nodes)
        {
            if (n.Type == "property" && n.GetString("prop") == old) n.Set("prop", newName);
            else if (n.Type == "sample_tex" && n.GetString("tex") == old) n.Set("tex", newName);
        }
        p.Name = newName;
        return true;
    }

    static Color SgPropertyBadgeColor(ShaderProperty p) => p.Type switch
    {
        "Color" => Color.Hex(0xE27BD8),
        "Vector2" => Color.Hex(0x56C6D9),
        "Texture2D" => Color.Hex(0xE59A4E),
        _ => Color.Hex(0x8BD46A),
    };
    static string SgPropertyBadgeText(ShaderProperty p) => p.Type switch
    {
        "Color" => "C",
        "Vector2" => "V2",
        "Texture2D" => "T",
        _ => "F",
    };

    static string SgPortDefaultLabel(ShaderNode node, int port)
    {
        if (node.Type == ShaderGraphData.MasterType)
        {
            return port switch
            {
                0 => "0.8 grey", 1 => "1.0", 2 => "0.0 (dielectric)", 3 => "0.5", 4 => "(0, 0, 1) no bump", 5 => "black (off)", 6 => "1.0",
                _ => "",
            };
        }
        if (node.Type == ShaderGraphData.VertexMasterType)
        {
            return port switch { 0 => "mesh position", 1 => "mesh normal", 2 => "mesh UV", _ => "" };
        }
        if (node.Type == ShaderGraphData.LightMasterType)
        {
            return port switch { 0 => "built-in PBR diffuse", 1 => "built-in PBR specular", _ => "" };
        }
        return "";
    }

    // ================================================================== panel entry
    public static void DrawShaderGraphPanel(EditorApp app, Rect r)
    {
        _sgNodeRects.Clear(); _sgPortRects.Clear(); _sgPropertyRects.Clear(); _sgAddMenuRects.Clear(); _sgFields.Clear(); _sgStageRects.Clear(); _sgCanvasRect = default; _sgCodeRect = default;
        PanelFrame(r, Theme.BgPanel);
        var body = new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2);
        float k = MathF.Max(1f, Gui.TextScale);
        var g = app.GraphData;
        if (g == null) { DrawSgEmptyState(app, body, k); return; }
        if (_sgLastStage != app.GraphStage || _sgLastGraph != app.GraphGuid)
        {
            // stage / graph switched: cancel any in-flight wire drag, node drag or marquee so nothing leaks across graphs
            _sgLastStage = app.GraphStage; _sgLastGraph = app.GraphGuid;
            _sgWireDrag = false; _sgWireFrom = -1; _sgWirePort = -1;
            _sgDragNode = -1; _sgDragOrig.Clear(); _sgDragMoved = false;
            _sgMarquee = false; _sgMarqueeMoved = false;
            _sgFrameSelectedReq = false;
        }
        if (app.GraphDirty) app.RefreshGraphCompileInfo();

        // ---------------- toolbar (stage tabs + WGSL preview toggle + compile status; editing actions live in context menus & shortcuts)
        float tbH = 28f * k;
        var tb = new Rect(body.x, body.y, body.width, tbH);
        D.Rect(tb, Color.Hex(0x333333));
        D.Rect(new Rect(tb.x, tb.yMax - 1, tb.width, 1), Theme.Border);
        float bx = tb.x + 8f;
        Icons.NodeGraph(new Rect(bx, tb.y + (tb.height - 17f) * 0.5f, 18, 17), Theme.AccentLine);
        bx += 23f;
        Gui.LabelClipped(new Rect(bx, tb.y, 100, tb.height), "Shader Graph", Theme.TextBright, TextAlign.Left, 12);
        bx += Gui.TextWidth("Shader Graph", 12) + 10f;
        Gui.LabelClipped(new Rect(bx, tb.y, 160, tb.height), "— " + g.Name, Theme.TextDim, TextAlign.Left, 12);
        bx += MathF.Min(170f, Gui.TextWidth("— " + g.Name, 12) + 14f) + 8f;
        // stage tabs (Godot VisualShader-style functions: Fragment / Vertex)
        var stageTabs = g.ShaderType == ShaderTypes.Spatial ? ShaderStages.All : new[] { ShaderStages.Fragment };
        foreach (var stage in stageTabs)
        {
            var sr = new Rect(bx, tb.y + 4f * k, 72f * k, tb.height - 4f * k);
            _sgStageRects[stage] = sr;
            bool act = app.GraphStage == stage;
            bool hov = Gui.Hover(sr);
            Color stageCol = stage == ShaderStages.Vertex ? Color.Hex(0xE5A85C) : stage == ShaderStages.Light ? Color.Hex(0xB6D46A) : Color.Hex(0x6FB7E8);
            if (act) { D.Rect(sr, Color.Hex(0x2A2A2A), 3f); D.Rect(new Rect(sr.x, sr.yMax - 2, sr.width, 2), stageCol); }
            else if (hov) D.Rect(sr, new Color(1, 1, 1, 0.07f), 3f);
            var dot = new Rect(sr.x + 8f, sr.center.y - 3f, 6f, 6f);
            D.Rect(dot, act ? stageCol : Color.Hex(0x666666), 1.5f);
            Gui.Label(new Rect(sr.x + 18f, sr.y, sr.width - 20f, sr.height), ShaderStages.Title(stage), act ? Theme.TextBright : (hov ? Theme.Text : Theme.TextDim), TextAlign.Left, 11);
            if (hov && In.LeftPressed) { Gui.Pressed(sr); app.SetGraphStage(stage); }
            bx = sr.xMax + 2f;
        }
        // right side: WGSL preview toggle + compile status chip
        {
            bool ok = app.GraphCompileOk;
            string statusTxt = ok ? "Compiled" : "Compile Error";
            Color sc = ok ? Color.Hex(0x7ED37B) : Color.Hex(0xF06A64);
            float sw = Gui.TextWidth(statusTxt, 11) + 26f;
            var sr = new Rect(tb.xMax - sw - 8f, tb.y, sw, tb.height);
            D.Circle(new Vector2(sr.x + 8f, sr.center.y), 3.6f, sc);
            Gui.Label(new Rect(sr.x + 15f, sr.y, sr.width - 15f, sr.height), statusTxt, sc, TextAlign.Left, 11);
            var codeBtn = new Rect(sr.x - 66f * k, tb.y + 4f * k, 58f * k, tb.height - 8f * k);
            if (Gui.Button(codeBtn, "WGSL", false, app.GraphShowCode ? ButtonStyle.Primary : ButtonStyle.Normal, "sg/code-toggle")) { app.GraphShowCode = !app.GraphShowCode; _sgCodeFocusPending = true; }
        }

        // ---------------- layout: blackboard | canvas | graph inspector (+ optional bottom WGSL code preview) | status bar
        float stH = 22f * k;
        var status = new Rect(body.x, body.yMax - stH, body.width, stH);
        var content = new Rect(body.x, body.y + tbH, body.width, MathF.Max(20f, body.height - tbH - stH));
        float codeH = 0f;
        if (app.GraphShowCode) codeH = Mathf.Clamp(content.height * 0.32f, 96f * k, 240f * k);
        float topH = MathF.Max(60f, content.height - (codeH > 0 ? codeH + 4f : 0f));
        var topRow = new Rect(content.x, content.y, content.width, topH);
        var codeRect = codeH > 0 ? new Rect(content.x, content.y + topH + 4f, content.width, codeH) : default;
        float bbW = MathF.Min(176f * k, topRow.width * 0.27f);
        float sbW = MathF.Min(204f * k, topRow.width * 0.30f);
        if (topRow.width < 560f) { bbW = MathF.Min(bbW, topRow.width * 0.22f); sbW = MathF.Min(sbW, topRow.width * 0.26f); }
        var bb = new Rect(topRow.x, topRow.y, bbW, topRow.height);
        var sb = new Rect(topRow.xMax - sbW, topRow.y, sbW, topRow.height);
        var canvas = new Rect(bb.xMax, topRow.y, MathF.Max(10f, sb.x - bb.xMax), topRow.height);
        _sgCanvasRect = canvas;

        DrawSgBlackboard(app, bb, g, k);
        bool bodyHover = body.Contains(In.MousePos) && !Gui.PopupOpen && !Gui.IsEditing;
        SgHandleShortcuts(app, canvas, g, bodyHover);
        DrawSgCanvas(app, canvas, g, k);
        DrawSgSidebar(app, sb, g, k);
        if (codeH > 0) DrawSgCodePane(app, codeRect, k);

        // ---------------- status bar
        D.Rect(status, Color.Hex(0x252525));
        D.Rect(new Rect(status.x, status.y, status.width, 1), Theme.Border);
        if (!string.IsNullOrEmpty(app.GraphCompileError))
        {
            string err = app.GraphCompileError.Replace('\n', ' ');
            Gui.LabelClipped(new Rect(status.x + 8, status.y, status.width - 24, status.height), "Error: " + err, Color.Hex(0xF08A84), TextAlign.Left, 11);
        }
        else
        {
            string left = (app.GraphCompileInfo.Length > 0 ? app.GraphCompileInfo + "  ·  " : "") + "WGSL compiled OK";
            string hint = "RMB: Add Node · Drag: Box Select · Ctrl+C/X/V/D/A · Del · Ctrl+S · F: Frame · MMB: Pan · Wheel: Zoom";
            float hintW = MathF.Min(status.width * 0.48f, Gui.TextWidth(hint, 10) + 12f);
            Gui.LabelClipped(new Rect(status.x + 8, status.y, status.width - hintW - 20, status.height), left, Theme.TextDim, TextAlign.Left, 11);
            Gui.LabelClipped(new Rect(status.xMax - hintW - 6, status.y, hintW, status.height), hint, Color.Hex(0x7C7C7C), TextAlign.Right, 10);
        }
    }

    static void DrawSgEmptyState(EditorApp app, Rect body, float k)
    {
        Gui.Label(new Rect(body.x, body.y + body.height * 0.36f, body.width, 22), "Shader Graph", Theme.TextBright, TextAlign.Center, 14);
        Gui.Label(new Rect(body.x, body.y + body.height * 0.36f + 26f, body.width, 20), "Double-click a .shadergraph asset in the Project panel to open it,", Theme.TextDim, TextAlign.Center, 11);
        Gui.Label(new Rect(body.x, body.y + body.height * 0.36f + 44f, body.width, 20), "or create a new one to start authoring a custom surface shader.", Theme.TextDim, TextAlign.Center, 11);
        var br = new Rect(body.center.x - 84f * k, body.y + body.height * 0.36f + 82f, 168f * k, 26f * k);
        if (Gui.Button(br, "Create Shader Graph", false, ButtonStyle.Primary, "sg/create")) app.CreateNewShaderGraph();
    }

    // ================================================================== shortcuts
    static void SgHandleShortcuts(EditorApp app, Rect canvas, ShaderGraphData g, bool panelHover)
    {
        if (!panelHover || g == null) return;
        bool ctrl = In.Ctrl;
        if (ctrl && In.KeyPressed(UIKey.S)) { app.SaveGraphNow(); return; }
        if (ctrl && In.KeyPressed(UIKey.C)) { app.CopyGraphSelection(); return; }
        if (ctrl && In.KeyPressed(UIKey.X)) { app.CutGraphSelection(); return; }
        if (ctrl && In.KeyPressed(UIKey.V))
        {
            if (app.HasGraphClipboard)
            {
                Vector2 w = canvas.Contains(In.MousePos) ? SgToWorld(app, canvas, In.MousePos) : new Vector2(app.GraphPanX, app.GraphPanY);
                app.PasteGraphClipboard(w.x, w.y);
            }
            return;
        }
        if (ctrl && In.KeyPressed(UIKey.D)) { app.DuplicateGraphSelection(); return; }
        if (ctrl && In.KeyPressed(UIKey.A)) { app.SelectAllGraphNodes(); return; }
        if (!ctrl && (In.KeyPressed(UIKey.Delete) || In.KeyPressed(UIKey.Backspace)))
        {
            if (app.GraphSelectedEdge != null || app.GraphSelectedNodes.Count > 0) app.DeleteGraphSelection();
            return;
        }
        if (!ctrl && In.KeyPressed(UIKey.F))
        {
            if (In.Shift) _sgFrameSelectedReq = true; else app.GraphNeedsFrame = true;
            return;
        }
        if (In.KeyPressed(UIKey.Escape) && _sgWireDrag) { _sgWireDrag = false; _sgWireFrom = -1; _sgWirePort = -1; }
    }

    // ================================================================== blackboard
    static void DrawSgBlackboard(EditorApp app, Rect bb, ShaderGraphData g, float k)
    {
        D.Rect(bb, Color.Hex(0x262626));
        D.Rect(new Rect(bb.xMax - 1, bb.y, 1, bb.height), Theme.Border);
        Gui.Label(new Rect(bb.x + 10, bb.y + 4f * k, bb.width - 14, 18f * k), "Blackboard", Theme.TextBright, TextAlign.Left, 12);
        Gui.LabelClipped(new Rect(bb.x + 10, bb.y + 20f * k, bb.width - 14, 14f * k), "Exposed Properties · shared by all stages", Theme.TextDim, TextAlign.Left, 10);
        var addR = new Rect(bb.x + 8, bb.yMax - 26f * k, bb.width - 16, 20f * k);
        if (Gui.Button(addR, "+ Add Property", false, ButtonStyle.Normal, "sg/add-prop")) SgAddProperty(app);

        var list = new Rect(bb.x, bb.y + 38f * k, bb.width, MathF.Max(20f, bb.height - 38f * k - 32f * k));
        float rowH = 22f * k;
        float scroll = Gui.BeginScroll("sg-bb", list, g.Properties.Count * rowH + 6f);
        float y = list.y + 3f - scroll;
        for (int i = 0; i < g.Properties.Count; i++)
        {
            var p = g.Properties[i];
            var row = new Rect(list.x + 4, y + i * rowH, list.width - 12, rowH - 2f);
            _sgPropertyRects[p.Name] = row;
            bool sel = app.GraphSelectedProperty == p.Name && app.GraphSelectedNodes.Count == 0;
            bool hover = Gui.Hover(row);
            if (sel) D.Rect(row, Theme.Selection, 3f);
            else if (hover) D.Rect(row, new Color(1, 1, 1, 0.06f), 3f);
            var badge = new Rect(row.x + 5, row.y + (row.height - 14f * k) * 0.5f, 16f * k, 14f * k);
            D.Rect(badge, SgPropertyBadgeColor(p).WithAlpha(0.85f), 2f);
            Gui.Label(badge, SgPropertyBadgeText(p), Color.Hex(0x151515), TextAlign.Center, 9);
            Gui.LabelClipped(new Rect(badge.xMax + 6, row.y, row.xMax - badge.xMax - 8, row.height), p.Name, sel ? Theme.SelectionText : Theme.Text, TextAlign.Left, 11);
            if (hover && In.LeftPressed) { Gui.Pressed(row); app.SelectGraphProperty(p.Name); }
        }
        if (g.Properties.Count == 0)
            Gui.LabelClipped(new Rect(list.x + 8, list.y + 6, list.width - 16, 18), "No properties yet", Theme.TextDisabled, TextAlign.Left, 10);
        Gui.EndScroll("sg-bb", list);
    }

    // ================================================================== canvas
    static void DrawSgCanvas(EditorApp app, Rect canvas, ShaderGraphData g, float k)
    {
        D.Rect(canvas, Color.Hex(0x1E1E1E));
        bool canvasHover = Gui.Hover(canvas);
        float zoom = app.GraphZoom;
        var stage = app.GraphStage;
        var nodes = SgStageNodes(g, stage);
        var edges = SgStageEdges(g, stage);

        // ---- pan (MMB drag) & zoom (wheel around the cursor)
        if (canvasHover && In.MiddlePressed)
        {
            _sgPanning = true; _sgPanStart = In.MousePos; _sgPanX0 = app.GraphPanX; _sgPanY0 = app.GraphPanY;
            Gui.ConsumeClick();
        }
        if (_sgPanning)
        {
            if (!In.MiddleDown) _sgPanning = false;
            else
            {
                Vector2 d = In.MousePos - _sgPanStart;
                app.GraphPanX = _sgPanX0 - d.x / zoom;
                app.GraphPanY = _sgPanY0 - d.y / zoom;
            }
        }
        if (canvasHover && In.Wheel != 0f && !Gui.PopupOpen)
        {
            Vector2 before = SgToWorld(app, canvas, In.MousePos);
            float nz = Mathf.Clamp(zoom * MathF.Pow(1.12f, In.Wheel), 0.5f, 1.75f);
            app.GraphZoom = nz;
            app.GraphPanX = before.x - (In.MousePos.x - canvas.center.x) / nz;
            app.GraphPanY = before.y - (In.MousePos.y - canvas.center.y) / nz;
            zoom = nz;
        }

        if (app.GraphNeedsFrame) { SgFrameNodes(app, canvas, nodes); app.GraphNeedsFrame = false; }
        if (_sgFrameSelectedReq)
        {
            _sgFrameSelectedReq = false;
            var sel = nodes.Where(n => app.GraphSelectedNodes.Contains(n.Id)).ToList();
            if (sel.Count > 0) SgFrameNodes(app, canvas, sel);
        }
        zoom = app.GraphZoom;
        SgComputeLayouts(app, canvas, nodes);

        // ---- hit testing (topmost node = later in the list)
        bool portHitOut = false, portHitIn = false;
        int hitOutNodeId = -1, hitOutPort = -1, hitInNodeId = -1, hitInPort = -1;
        if (canvasHover && !Gui.PopupOpen)
        {
            for (int ni = nodes.Count - 1; ni >= 0; ni--)
            {
                var n = nodes[ni];
                if (!_sgLayouts.TryGetValue(n.Id, out var l) || l.Def == null) continue;
                float hitR = l.PortR + 4.5f;
                bool found = false;
                for (int pi = 0; pi < l.Def.Outputs.Length; pi++)
                    if ((In.MousePos - SgOutPort(l, pi)).sqrMagnitude <= hitR * hitR) { hitOutNodeId = n.Id; hitOutPort = pi; portHitOut = true; found = true; break; }
                if (found) break;
                for (int pi = 0; pi < l.Def.Inputs.Length; pi++)
                    if ((In.MousePos - SgInPort(l, pi)).sqrMagnitude <= hitR * hitR) { hitInNodeId = n.Id; hitInPort = pi; portHitIn = true; found = true; break; }
                if (found) break;
            }
        }
        int bodyHitNode = -1;
        if (canvasHover && !Gui.PopupOpen && !portHitOut && !portHitIn)
        {
            for (int ni = nodes.Count - 1; ni >= 0; ni--)
            {
                var n = nodes[ni];
                if (_sgLayouts.TryGetValue(n.Id, out var l) && l.R.Contains(In.MousePos)) { bodyHitNode = n.Id; break; }
            }
        }
        ShaderEdge edgeHit = null;
        if (canvasHover && !Gui.PopupOpen && bodyHitNode < 0 && !portHitOut && !portHitIn)
            edgeHit = SgEdgeAt(g, edges, In.MousePos);

        // ---- interaction
        if (canvasHover && !Gui.PopupOpen)
        {
            if (In.LeftPressed)
            {
                if (portHitOut)
                {
                    _sgWireDrag = true; _sgWireFrom = hitOutNodeId; _sgWirePort = hitOutPort;
                    Gui.ConsumeClick();
                }
                else if (bodyHitNode >= 0)
                {
                    var n = g.FindNode(bodyHitNode);
                    if (n != null)
                    {
                        if (In.Shift || In.Ctrl)
                        {
                            app.ToggleGraphNodeSelection(n.Id);
                            Gui.ConsumeClick();
                        }
                        else
                        {
                            if (!app.GraphSelectedNodes.Contains(n.Id)) app.SelectGraphNode(n.Id);
                            // bring the clicked node to the front of the draw order
                            g.Nodes.Remove(n); g.Nodes.Add(n);
                            _sgDragNode = n.Id;
                            _sgDragStartWorld = SgToWorld(app, canvas, In.MousePos);
                            _sgDragOrig.Clear();
                            foreach (var id in app.GraphSelectedNodes) { var sn = g.FindNode(id); if (sn != null) _sgDragOrig[id] = (sn.X, sn.Y); }
                            _sgDragMoved = false;
                            Gui.ConsumeClick();
                        }
                    }
                }
                else if (edgeHit != null)
                {
                    app.SelectGraphEdge(edgeHit);
                    Gui.ConsumeClick();
                }
                else
                {
                    _sgMarquee = true; _sgMarqueeStart = In.MousePos; _sgMarqueeAdd = In.Shift || In.Ctrl; _sgMarqueeMoved = false;
                    Gui.ConsumeClick();
                }
            }
            else if (In.RightPressed && !_sgWireDrag && !_sgMarquee)
            {
                if (bodyHitNode >= 0)
                {
                    var n = g.FindNode(bodyHitNode);
                    if (n != null)
                    {
                        if (!app.GraphSelectedNodes.Contains(n.Id)) app.SelectGraphNode(n.Id);
                        OpenGraphContextMenu(app, In.MousePos, n);
                    }
                }
                else if (edgeHit != null)
                {
                    app.SelectGraphEdge(edgeHit);
                    OpenGraphContextMenu(app, In.MousePos, null);
                }
                else
                {
                    Vector2 world = SgToWorld(app, canvas, In.MousePos);
                    OpenGraphAddMenu(app, new Rect(In.MousePos.x, In.MousePos.y, 1, 1), world);
                }
                Gui.ConsumeClick();
            }
        }

        // marquee box selection
        if (_sgMarquee)
        {
            if (In.LeftDown)
            {
                if ((In.MousePos - _sgMarqueeStart).sqrMagnitude > 16f) _sgMarqueeMoved = true;
            }
            else
            {
                if (_sgMarqueeMoved)
                {
                    Rect mr = SgRectOf(_sgMarqueeStart, In.MousePos);
                    var ids = new List<int>();
                    foreach (var n in nodes) if (_sgLayouts.TryGetValue(n.Id, out var l) && l.R.Overlaps(mr)) ids.Add(n.Id);
                    app.SelectGraphNodes(ids, _sgMarqueeAdd);
                }
                else if (!_sgMarqueeAdd) app.ClearGraphSelection();
                _sgMarquee = false; _sgMarqueeMoved = false;
            }
        }

        // dragging all selected nodes
        if (_sgDragNode >= 0)
        {
            var primary = g.FindNode(_sgDragNode);
            if (primary == null) { _sgDragNode = -1; _sgDragOrig.Clear(); _sgDragMoved = false; }
            else if (In.LeftDown)
            {
                Vector2 wm = SgToWorld(app, canvas, In.MousePos);
                Vector2 delta = wm - _sgDragStartWorld;
                if (!_sgDragMoved && delta.sqrMagnitude > 2.25f) _sgDragMoved = true;
                if (_sgDragMoved && _sgDragOrig.TryGetValue(_sgDragNode, out var po))
                {
                    float sx = MathF.Round((po.x + delta.x) / 4f) * 4f - po.x;
                    float sy = MathF.Round((po.y + delta.y) / 4f) * 4f - po.y;
                    foreach (var kv in _sgDragOrig)
                    {
                        var n = g.FindNode(kv.Key);
                        if (n != null) { n.X = kv.Value.x + sx; n.Y = kv.Value.y + sy; }
                    }
                }
            }
            else
            {
                if (_sgDragMoved) app.MarkGraphDirty();
                _sgDragNode = -1; _sgDragOrig.Clear(); _sgDragMoved = false;
            }
        }

        // wire dragging
        if (_sgWireDrag)
        {
            if (In.KeyPressed(UIKey.Escape)) { _sgWireDrag = false; _sgWireFrom = -1; _sgWirePort = -1; }
            else if (!In.LeftDown)
            {
                if (hitInNodeId >= 0 && hitInPort >= 0 && hitInNodeId != _sgWireFrom)
                {
                    if (g.Connect(_sgWireFrom, _sgWirePort, hitInNodeId, hitInPort) != null) app.MarkGraphDirty();
                }
                _sgWireDrag = false; _sgWireFrom = -1; _sgWirePort = -1;
            }
        }

        // recompute layouts after node moves so the frame draws the new position immediately
        SgComputeLayouts(app, canvas, nodes);

        // ---- draw (clipped to the canvas)
        Gui.PushClip(canvas);
        // grid
        {
            float step = 32f * zoom;
            float sx0 = canvas.center.x - app.GraphPanX * zoom;
            float sy0 = canvas.center.y - app.GraphPanY * zoom;
            int n0 = (int)MathF.Floor((canvas.x - sx0) / step);
            int n1 = (int)MathF.Ceiling((canvas.xMax - sx0) / step);
            for (int i = n0; i <= n1; i++)
            {
                float x = sx0 + i * step;
                if (x < canvas.x || x > canvas.xMax) continue;
                bool major = i % 4 == 0;
                D.Rect(new Rect(MathF.Round(x), canvas.y, 1, canvas.height), new Color(1, 1, 1, major ? 0.085f : 0.045f));
            }
            n0 = (int)MathF.Floor((canvas.y - sy0) / step);
            n1 = (int)MathF.Ceiling((canvas.yMax - sy0) / step);
            for (int i = n0; i <= n1; i++)
            {
                float y = sy0 + i * step;
                if (y < canvas.y || y > canvas.yMax) continue;
                bool major = i % 4 == 0;
                D.Rect(new Rect(canvas.x, MathF.Round(y), canvas.width, 1), new Color(1, 1, 1, major ? 0.085f : 0.045f));
            }
        }

        // edges
        foreach (var e in edges)
        {
            if (!_sgLayouts.TryGetValue(e.From, out var lf) || !_sgLayouts.TryGetValue(e.To, out var lt)) continue;
            if (lf.Def == null || lt.Def == null) continue;
            if (e.FromPort < 0 || e.FromPort >= lf.Def.Outputs.Length || e.ToPort < 0 || e.ToPort >= lt.Def.Inputs.Length) continue;
            Vector2 a = SgOutPort(lf, e.FromPort), b = SgInPort(lt, e.ToPort);
            var srcNode = g.FindNode(e.From);
            var type = srcNode != null ? ShaderGraphLibrary.OutputType(g, srcNode, e.FromPort) : ShaderPortType.Float;
            Color col = ShaderGraphLibrary.PortColor(type);
            bool sel = app.GraphSelectedEdge != null && app.GraphSelectedEdge.From == e.From && app.GraphSelectedEdge.FromPort == e.FromPort && app.GraphSelectedEdge.To == e.To && app.GraphSelectedEdge.ToPort == e.ToPort;
            float wob = MathF.Max(2.2f, 2.6f * MathF.Min(1.1f, zoom));
            DrawSgCurve(a, b, wob + 1.6f, new Color(0, 0, 0, 0.45f));
            DrawSgCurve(a, b, wob, sel ? Color.white : col.WithAlpha(0.92f));
        }

        // wire preview
        if (_sgWireDrag && _sgLayouts.TryGetValue(_sgWireFrom, out var lw) && lw.Def != null && _sgWirePort >= 0 && _sgWirePort < lw.Def.Outputs.Length)
        {
            Vector2 a = SgOutPort(lw, _sgWirePort);
            Vector2 b = In.MousePos;
            var srcNode = g.FindNode(_sgWireFrom);
            var type = srcNode != null ? ShaderGraphLibrary.OutputType(g, srcNode, _sgWirePort) : ShaderPortType.Float;
            DrawSgCurve(a, b, 2.4f, ShaderGraphLibrary.PortColor(type).WithAlpha(0.9f));
            D.Circle(b, 3.5f, ShaderGraphLibrary.PortColor(type));
        }

        // nodes
        foreach (var n in nodes)
        {
            if (!_sgLayouts.TryGetValue(n.Id, out var l) || l.Def == null) continue;
            if (!canvas.Overlaps(l.R.Expand(8))) continue;
            var r = l.R;
            bool selected = app.GraphSelectedNodes.Contains(n.Id);
            bool primary = app.GraphSelectedNode == n.Id && selected;
            bool hover = canvasHover && r.Contains(In.MousePos) && !Gui.PopupOpen;
            Color cat = ShaderGraphLibrary.CategoryColor(l.Def.Category);
            D.Shadow(r.Expand(1.5f), 4f, 8f, new Color(0, 0, 0, 0.34f));
            D.Rect(r, Color.Hex(0x2F2F2F), 4f);
            D.Rect(new Rect(r.x, r.y, r.width, l.HeaderH), cat, 4f);
            D.Rect(new Rect(r.x, r.y + l.HeaderH * 0.55f, r.width, l.HeaderH * 0.45f), cat);
            D.Border(r, selected ? (primary ? Theme.AccentLine : Theme.Accent) : (hover ? Color.Hex(0x6E6E6E) : Color.Hex(0x141414)), 4f, selected ? 2f : 1f);

            // header title — text scales with the canvas zoom so labels never clip when zoomed out
            float baseTextScale = Gui.TextScale;
            Gui.TextScale = baseTextScale * MathF.Max(0.45f, MathF.Min(1.15f, zoom));
            Gui.PushClip(new Rect(r.x + 1, r.y, r.width - 2, l.HeaderH));
            float titleH = Gui.FontHeight(12) + 2f;
            Gui.LabelClipped(new Rect(r.x + 7f * MathF.Max(0.7f, zoom), r.y + (l.HeaderH - titleH) * 0.5f, r.width - 12f, titleH), ShaderGraphLibrary.NodeTitle(g, n), Color.Hex(0xF2F2F2), TextAlign.Left, 12);
            Gui.PopClip();

            // ports
            for (int pi = 0; pi < l.Def.Inputs.Length; pi++)
            {
                var pd = l.Def.Inputs[pi];
                Vector2 pc = SgInPort(l, pi);
                var ptype = ShaderGraphLibrary.PortType(g, n.Id, false, pi);
                Color portCol = ShaderGraphLibrary.PortColor(ptype);
                bool connected = g.HasInputEdge(n.Id, pi);
                bool over = canvasHover && _sgWireDrag && (In.MousePos - pc).sqrMagnitude <= (l.PortR + 4.5f) * (l.PortR + 4.5f);
                if (r.width * zoom > 60f)
                    Gui.LabelClipped(new Rect(pc.x + 9f * zoom, pc.y - l.RowH * 0.5f, r.width * 0.56f, l.RowH), pd.Name, connected ? Color.Hex(0xDADADA) : Color.Hex(0xB8B8B8), TextAlign.Left, 11);
                if (over) D.Ring(pc, l.PortR + 3.2f, Color.white, 1.6f);
                D.Circle(pc, l.PortR, connected ? portCol : Color.Hex(0x242424));
                D.Ring(pc, l.PortR, portCol, 1.5f);
                _sgPortRects[n.Id + "|0|" + pi] = new Rect(pc.x - l.PortR - 4f, pc.y - l.PortR - 4f, l.PortR * 2 + 8f, l.PortR * 2 + 8f);
            }
            for (int pi = 0; pi < l.Def.Outputs.Length; pi++)
            {
                var pd = l.Def.Outputs[pi];
                Vector2 pc = SgOutPort(l, pi);
                var ptype = ShaderGraphLibrary.OutputType(g, n, pi);
                Color portCol = ShaderGraphLibrary.PortColor(ptype);
                bool fromThis = _sgWireDrag && _sgWireFrom == n.Id && _sgWirePort == pi;
                if (r.width * zoom > 60f)
                    Gui.LabelClipped(new Rect(r.xMax - r.width * 0.56f - 9f * zoom, pc.y - l.RowH * 0.5f, r.width * 0.56f, l.RowH), pd.Name, Color.Hex(0xDADADA), TextAlign.Right, 11);
                if (fromThis) D.Ring(pc, l.PortR + 3.2f, Color.white, 1.6f);
                D.Circle(pc, l.PortR, portCol);
                D.Ring(pc, l.PortR, Color.Hex(0x1A1A1A), 1.2f);
                _sgPortRects[n.Id + "|1|" + pi] = new Rect(pc.x - l.PortR - 4f, pc.y - l.PortR - 4f, l.PortR * 2 + 8f, l.PortR * 2 + 8f);
            }
            Gui.TextScale = baseTextScale;
            _sgNodeRects[n.Id] = r;
        }

        // marquee rectangle
        if (_sgMarquee && _sgMarqueeMoved)
        {
            var mr = SgRectOf(_sgMarqueeStart, In.MousePos);
            D.Rect(mr, Theme.Accent.WithAlpha(0.14f));
            D.Border(mr, Theme.AccentLine, 0f, 1.4f);
        }
        Gui.PopClip();
    }

    static Rect SgRectOf(Vector2 a, Vector2 b)
        => new(MathF.Min(a.x, b.x), MathF.Min(a.y, b.y), MathF.Max(2f, MathF.Abs(b.x - a.x)), MathF.Max(2f, MathF.Abs(b.y - a.y)));

    static List<Vector2> SgCurvePoints(Vector2 a, Vector2 b, int steps = 18)
    {
        float dx = b.x - a.x;
        float c = MathF.Max(42f, MathF.Abs(dx) * 0.5f);
        Vector2 c1 = new(a.x + c, a.y), c2 = new(b.x - c, b.y);
        var pts = new List<Vector2>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps, u = 1f - t;
            float x = u * u * u * a.x + 3 * u * u * t * c1.x + 3 * u * t * t * c2.x + t * t * t * b.x;
            float y = u * u * u * a.y + 3 * u * u * t * c1.y + 3 * u * t * t * c2.y + t * t * t * b.y;
            pts.Add(new Vector2(x, y));
        }
        return pts;
    }

    static void DrawSgCurve(Vector2 a, Vector2 b, float thickness, Color col)
    {
        var pts = SgCurvePoints(a, b);
        for (int i = 0; i + 1 < pts.Count; i++) D.Line(pts[i], pts[i + 1], thickness, col);
    }

    static float SgDistToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a; float len2 = ab.sqrMagnitude;
        if (len2 < 1e-6f) return (p - a).magnitude;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
        return (p - (a + ab * t)).magnitude;
    }

    static ShaderEdge SgEdgeAt(ShaderGraphData g, List<ShaderEdge> edges, Vector2 mouse)
    {
        ShaderEdge best = null; float bestD = 7f;
        foreach (var e in edges)
        {
            if (!_sgLayouts.TryGetValue(e.From, out var lf) || !_sgLayouts.TryGetValue(e.To, out var lt)) continue;
            if (lf.Def == null || lt.Def == null) continue;
            if (e.FromPort < 0 || e.FromPort >= lf.Def.Outputs.Length || e.ToPort < 0 || e.ToPort >= lt.Def.Inputs.Length) continue;
            var pts = SgCurvePoints(SgOutPort(lf, e.FromPort), SgInPort(lt, e.ToPort), 14);
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                float d = SgDistToSegment(mouse, pts[i], pts[i + 1]);
                if (d < bestD) { bestD = d; best = e; }
            }
        }
        return best;
    }

    // ================================================================== add-node menu (searchable) & context menus
    static void OpenGraphAddMenu(EditorApp app, Rect anchor, Vector2 worldPos)
    {
        var defs = ShaderGraphLibrary.MenuDefsFor(app.GraphStage);
        float k = MathF.Max(1f, Gui.TextScale);
        const float width = 232f, headerH = 20f, rowH = 22f, pad = 5f, searchH = 26f;
        var rows = new List<(string cat, ShaderNodeDef def)>();
        foreach (var cat in ShaderGraphLibrary.MenuCategories)
            foreach (var d in defs) if (d.Category == cat) rows.Add((cat, d));
        float h = pad * 2 + searchH;
        string lastCat = null;
        foreach (var (cat, _) in rows) { if (cat != lastCat) { h += headerH; lastCat = cat; } h += rowH; }
        _sgAddMenuRects.Clear();
        _sgAddSearch = "";
        Gui.BeginTextEdit("sg-add-search", "");
        Gui.OpenPopup("sg-add-menu", anchor, width, pr =>
        {
            var bg = new Rect(pr.x, pr.y, pr.width, h);
            D.Shadow(bg, 4, 9, new Color(0, 0, 0, 0.5f));
            D.Rect(bg, Color.Hex(0x383838), 4f);
            D.Border(bg, Theme.Border, 4f, 1f);
            float y = bg.y + pad;
            var searchR = new Rect(bg.x + pad, y, bg.width - pad * 2, 20f * k);
            if (Gui.IsEditing && Gui.EditingId == "sg-add-search") _sgAddSearch = Gui.EditingText;
            string txt = _sgAddSearch;
            Gui.TextField(searchR, ref txt, "Search nodes…", "sg-add-search");
            y += searchH;
            string filter = (_sgAddSearch ?? "").Trim();
            bool matches(ShaderNodeDef d) => filter.Length == 0 || d.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) || d.Type.Contains(filter, StringComparison.OrdinalIgnoreCase) || d.Category.Contains(filter, StringComparison.OrdinalIgnoreCase);
            bool any = false;
            lastCat = null;
            foreach (var (cat, d) in rows)
            {
                if (!matches(d)) continue;
                any = true;
                if (cat != lastCat)
                {
                    Gui.Label(new Rect(bg.x + 10, y, bg.width - 20, headerH), cat, Theme.TextDim, TextAlign.Left, 10);
                    y += headerH; lastCat = cat;
                }
                var row = new Rect(bg.x + 3, y, bg.width - 6, rowH - 1);
                _sgAddMenuRects[d.Type] = row;
                bool hover = Gui.Hover(row);
                if (hover) D.Rect(row, Theme.Selection, 3f);
                var dot = new Rect(row.x + 9, row.center.y - 3.5f, 7, 7);
                D.Rect(dot, ShaderGraphLibrary.CategoryColor(d.Category), 2f);
                Gui.LabelClipped(new Rect(row.x + 22, row.y, row.width - 26, row.height), d.Title, hover ? Theme.SelectionText : Theme.Text, TextAlign.Left, 12);
                if (hover && In.LeftPressed)
                {
                    Gui.CancelEdit();
                    Gui.ConsumeClick();
                    var n = app.AddGraphNode(d.Type, worldPos.x, worldPos.y);
                    if (n != null) app.SelectGraphNode(n.Id);
                    Gui.RequestPopupClose();
                }
                y += rowH;
            }
            if (!any)
                Gui.Label(new Rect(bg.x + 10, y, bg.width - 20, rowH), "No nodes match", Theme.TextDisabled, TextAlign.Left, 11);
        }, h);
    }

    static void OpenGraphContextMenu(EditorApp app, Vector2 mousePos, ShaderNode node)
    {
        const float width = 176f, rowH = 23f, pad = 4f;
        var items = new List<(string label, Action act)>();
        if (node != null)
        {
            bool hasSelectable = app.GraphSelectedNodes.Any(id => { var n = app.GraphData.FindNode(id); return n != null && !app.GraphData.IsStageOutput(n); });
            if (hasSelectable)
            {
                items.Add(("Copy", () => app.CopyGraphSelection()));
                items.Add(("Cut", () => app.CutGraphSelection()));
                items.Add(("Duplicate", () => app.DuplicateGraphSelection()));
                items.Add(("Delete", () => app.DeleteGraphSelection()));
            }
            items.Add(("Frame Selection", () => _sgFrameSelectedReq = true));
        }
        else items.Add(("Delete Connection", () => { if (app.GraphSelectedEdge != null) { app.GraphData.RemoveEdge(app.GraphSelectedEdge); app.ClearGraphSelection(); app.MarkGraphDirty(); } }));
        float h = items.Count * rowH + pad * 2;
        Gui.OpenPopup("sg-context", new Rect(mousePos.x, mousePos.y, 1, 1), width, pr =>
        {
            var bg = new Rect(pr.x, pr.y, pr.width, h);
            D.Shadow(bg, 3, 7, new Color(0, 0, 0, 0.45f));
            D.Rect(bg, Color.Hex(0x383838), 3f);
            D.Border(bg, Theme.Border, 3f, 1f);
            for (int i = 0; i < items.Count; i++)
            {
                var row = new Rect(bg.x + 3, bg.y + pad + i * rowH, bg.width - 6, rowH - 1);
                bool hover = Gui.Hover(row);
                if (hover) D.Rect(row, Theme.Selection, 2f);
                Gui.Label(new Rect(row.x + 8, row.y, row.width - 12, row.height), items[i].label, hover ? Theme.SelectionText : Theme.Text, TextAlign.Left, 12);
                if (hover && In.LeftPressed) { Gui.ConsumeClick(); items[i].act(); Gui.RequestPopupClose(); }
            }
        }, h);
    }

    // ================================================================== WGSL code preview pane
    static readonly HashSet<string> SgCodeKeywords = new() { "fn", "let", "var", "return", "struct", "if", "else", "for", "while", "const", "true", "false", "discard", "continue", "break", "switch", "case", "default" };
    static readonly HashSet<string> SgCodeTypes = new()
    {
        "f32", "i32", "u32", "bool", "vec2f", "vec3f", "vec4f", "vec2", "vec3", "vec4", "mat2x2f", "mat3x3f", "mat4x4f", "mat4x4",
        "array", "texture_2d", "sampler", "sampler_comparison", "texture_depth_2d",
    };

    static void DrawSgCodePane(EditorApp app, Rect codeRect, float k)
    {
        _sgCodeRect = codeRect;
        D.Rect(codeRect, Color.Hex(0x161616));
        D.Border(codeRect, Theme.Border, 0f, 1f);
        float headH = 22f * k;
        var head = new Rect(codeRect.x, codeRect.y, codeRect.width, headH);
        D.Rect(head, Color.Hex(0x2A2A2A));
        D.Rect(new Rect(head.x, head.yMax - 1, head.width, 1), Theme.Border);
        string code = app.GraphGeneratedWgsl ?? "";
        bool hasErr = !string.IsNullOrEmpty(app.GraphCompileError) && code.Length == 0;
        string[] lines = hasErr ? app.GraphCompileError.Split('\n') : code.Replace("\r", "").Split('\n');
        Gui.Label(new Rect(head.x + 9, head.y, 200, head.height), "Generated WGSL", Theme.TextBright, TextAlign.Left, 11);
        Gui.Label(new Rect(head.x + 108, head.y, head.width - 240, head.height), hasErr ? "compile errors" : $"{lines.Length} lines · live preview", Theme.TextDim, TextAlign.Left, 10);
        Gui.Label(new Rect(head.xMax - 122, head.y, 114, head.height), "read-only", Theme.TextDisabled, TextAlign.Right, 10);

        var area = new Rect(codeRect.x + 1, head.yMax, codeRect.width - 2, codeRect.height - headH - 1);
        float lineH = 15f * k;
        int size = 10;
        int numW = Math.Max(30, (int)(42f * k));
        float totalH = lines.Length * lineH + 8f;
        if (app.GraphStage != _sgCodeLastStage || app.GraphGuid != _sgCodeLastGuid) { _sgCodeLastStage = app.GraphStage; _sgCodeLastGuid = app.GraphGuid; _sgCodeFocusPending = true; }
        float scroll = Gui.BeginScroll("sg-wgsl", area, totalH);
        if (_sgCodeFocusPending && !hasErr)
        {
            _sgCodeFocusPending = false;
            // start at the generated function of the active stage (eval_vertex / eval_graph) instead of the Common includes
            string needle = app.GraphStage == ShaderStages.Vertex ? "fn eval_vertex" : app.GraphStage == ShaderStages.Light ? "lcDefaultDiffuse" : "fn eval_graph";
            int idx = Array.FindIndex(lines, l => l.Contains(needle));
            if (idx >= 0)
            {
                float target = MathF.Max(0f, (idx - 1) * lineH);
                target = MathF.Min(target, MathF.Max(0f, totalH - area.height));
                Gui.SetScrollY("sg-wgsl", target);
                scroll = target;
            }
        }
        int first = Math.Max(0, (int)((scroll - 4f) / lineH));
        int visible = (int)(area.height / lineH) + 2;
        int last = Math.Min(lines.Length - 1, first + visible);
        for (int i = first; i <= last; i++)
        {
            float y = area.y + 4f + i * lineH - scroll;
            if (y + lineH < area.y - 1 || y > area.yMax + 1) continue;
            string num = (i + 1).ToString(CultureInfo.InvariantCulture);
            Gui.Label(new Rect(area.x + 2, y, numW - 4, lineH), num, Color.Hex(0x5A5A5A), TextAlign.Right, 9);
            string line = lines[i];
            if (hasErr)
                Gui.LabelClipped(new Rect(area.x + numW + 4, y, area.width - numW - 10, lineH), line, Color.Hex(0xF08A84), TextAlign.Left, size);
            else
                SgDrawCodeLine(line, area.x + numW + 4, y, lineH, size);
        }
        Gui.EndScroll("sg-wgsl", area);
    }

    static void SgDrawCodeLine(string line, float x, float y, float lineH, int size)
    {
        if (string.IsNullOrEmpty(line)) return;
        line = line.Replace("\t", "  ");
        if (line.Length > 0 && line[^1] == '\r') line = line[..^1];
        int i = 0, n = line.Length;
        float cx = x;
        while (i < n)
        {
            char c = line[i];
            if (c == ' ')
            {
                int j = i; while (j < n && line[j] == ' ') j++;
                cx += Gui.TextWidth(" ", size) * (j - i);
                i = j;
                continue;
            }
            if (c == '/' && i + 1 < n && line[i + 1] == '/')
            {
                string com = line.Substring(i);
                Gui.Label(new Rect(cx, y, Gui.TextWidth(com, size) + 6f, lineH), com, Color.Hex(0x6A9955), TextAlign.Left, size);
                break;
            }
            if (char.IsLetter(c) || c == '_' || c == '@')
            {
                int j = i + 1;
                while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '_')) j++;
                string tok = line.Substring(i, j - i);
                Color col = tok[0] == '@' ? Color.Hex(0x4FC1FF) : SgCodeKeywords.Contains(tok) ? Color.Hex(0xC586C0) : SgCodeTypes.Contains(tok) ? Color.Hex(0x4EC9B0) : Color.Hex(0xD4D4D4);
                float tw = Gui.TextWidth(tok, size);
                Gui.Label(new Rect(cx, y, tw + 4f, lineH), tok, col, TextAlign.Left, size);
                cx += tw;
                i = j;
                continue;
            }
            if (char.IsDigit(c))
            {
                int j = i + 1;
                while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '.')) j++;
                string tok = line.Substring(i, j - i);
                float tw = Gui.TextWidth(tok, size);
                Gui.Label(new Rect(cx, y, tw + 4f, lineH), tok, Color.Hex(0xD19A66), TextAlign.Left, size);
                cx += tw;
                i = j;
                continue;
            }
            // run of punctuation / operators
            int p = i + 1;
            while (p < n && !(char.IsLetterOrDigit(line[p]) || line[p] == '_' || line[p] == '@' || line[p] == ' ') && !(line[p] == '/' && p + 1 < n && line[p + 1] == '/')) p++;
            string ptok = line.Substring(i, p - i);
            float pw = Gui.TextWidth(ptok, size);
            Gui.Label(new Rect(cx, y, pw + 4f, lineH), ptok, Color.Hex(0xB4B4B4), TextAlign.Left, size);
            cx += pw;
            i = p;
        }
    }

    // ================================================================== graph inspector sidebar
    static void DrawSgSidebar(EditorApp app, Rect sb, ShaderGraphData g, float k)
    {
        D.Rect(sb, Color.Hex(0x262626));
        D.Rect(new Rect(sb.x, sb.y, 1, sb.height), Theme.Border);
        float pad = 8f;
        float cw = sb.width - pad * 2 - 6f;
        var viewR = new Rect(sb.x + 1, sb.y, sb.width - 2, sb.height);
        float contentH = MathF.Max(viewR.height, 780f * k);
        float scrollY = Gui.BeginScroll("sg-sidebar", viewR, contentH);
        var c = new Gui.Cursor(new Rect(sb.x + pad, sb.y + 6f * k - scrollY, cw, sb.height - 10f), 4f * k);
        void SgSidebarBody()
        {
        void Field(string id, Rect rr) { if (id != null) _sgFields[id] = rr; }
        void SectionTitle(string text)
        {
            var rr = c.Row(20f * k);
            D.Rect(rr, Color.Hex(0x333333), 3f);
            Gui.Label(new Rect(rr.x + 7, rr.y, rr.width - 12, rr.height), text, Theme.TextBright, TextAlign.Left, 11);
        }
        void RowLabel(string label, float h, Action<Rect> field)
        {
            var rr = c.Row(h);
            Gui.LabelClipped(new Rect(rr.x + 2, rr.y, 76f * k, h), label, Theme.TextDim, TextAlign.Left, 11);
            field(new Rect(rr.x + 80f * k, rr.y, rr.width - 80f * k, h));
        }

        // multiple selected nodes: selection summary with bulk actions
        if (app.GraphSelectedNodes.Count > 1)
        {
            SectionTitle("Selection");
            var info = c.Row(18f * k);
            Gui.LabelClipped(new Rect(info.x + 2, info.y, info.width - 4, info.height), $"{app.GraphSelectedNodes.Count} nodes selected", Theme.TextBright, TextAlign.Left, 11);
            c.Space(2f);
            var row1 = c.Row(22f * k);
            if (Gui.Button(new Rect(row1.x, row1.y, 76f * k, 20f * k), "Duplicate", false, ButtonStyle.Normal, "sg/multi-dup")) app.DuplicateGraphSelection();
            if (Gui.Button(new Rect(row1.x + 82f * k, row1.y, 54f * k, 20f * k), "Copy", false, ButtonStyle.Normal, "sg/multi-copy")) app.CopyGraphSelection();
            if (Gui.Button(new Rect(row1.x + 142f * k, row1.y, 44f * k, 20f * k), "Cut", false, ButtonStyle.Normal, "sg/multi-cut")) app.CutGraphSelection();
            c.Space(2f);
            var row2 = c.Row(22f * k);
            if (Gui.Button(new Rect(row2.x, row2.y, 96f * k, 20f * k), "Delete Nodes", false, ButtonStyle.Normal, "sg/multi-del")) app.DeleteGraphSelection();
            c.Space(4f);
            var hint = c.Row(54f * k);
            SgWrapLabel(new Rect(hint.x, hint.y, hint.width, hint.height), "Drag any selected node to move the whole selection. Ctrl/Shift+click toggles single nodes; drag on empty canvas to box select.", Theme.TextDim, 10, 13f * k);
            return;
        }

        ShaderNode node = app.GraphSelectedNode >= 0 ? g.FindNode(app.GraphSelectedNode) : null;
        if (node != null)
        {
            var def = ShaderGraphLibrary.GetDef(node.Type);
            SectionTitle(g.IsStageOutput(node) ? "Stage Output" : "Node Settings");
            var titleRow = c.Row(18f * k);
            Gui.LabelClipped(new Rect(titleRow.x + 2, titleRow.y, titleRow.width - 4, titleRow.height), def?.Title ?? node.Type, Theme.TextBright, TextAlign.Left, 12);
            if (g.IsStageOutput(node))
            {
                // explain optional stage inputs & defaults (the stage output node is never a required parameter list: unconnected ports use defaults)
                var descR = c.Row((node.Type == ShaderGraphData.LightMasterType ? 84f : 58f) * k);
                SgWrapLabel(new Rect(descR.x, descR.y, descR.width, descR.height), def?.Description ?? "", Theme.TextDim, 10, 13f * k);
                c.Space(2f);
                for (int i = 0; i < def.Inputs.Length; i++)
                {
                    bool conn = g.HasInputEdge(node.Id, i);
                    var rr = c.Row(17f * k);
                    var dotR = new Rect(rr.x + 4, rr.center.y - 3f, 6, 6);
                    D.Rect(dotR, ShaderGraphLibrary.PortColor(def.Inputs[i].Type), 1.5f);
                    Gui.LabelClipped(new Rect(rr.x + 15, rr.y, 88f * k, rr.height), def.Inputs[i].Name, conn ? Theme.Text : Theme.TextDim, TextAlign.Left, 10);
                    string val = conn ? "connected" : "default: " + SgPortDefaultLabel(node, i);
                    Gui.LabelClipped(new Rect(rr.x + 104f * k, rr.y, rr.width - 104f * k, rr.height), val, Theme.TextDim, TextAlign.Left, 10);
                }
                return;
            }
            if (!string.IsNullOrEmpty(def?.Description)) { var descR = c.Row(30f * k); SgWrapLabel(new Rect(descR.x, descR.y, descR.width, descR.height), def.Description, Theme.TextDim, 10, 13f * k); }
            bool dirty = false;
            switch (node.Type)
            {
                case "property":
                    {
                        var names = g.Properties.Where(p => !p.IsTexture).Select(p => p.Name).ToArray();
                        RowLabel("Property", 20f * k, fr =>
                        {
                            Field("sg/param-prop", fr);
                            if (names.Length == 0) { Gui.Box(fr, Gui.ColField, Gui.ColFieldBorder, 2f); Gui.LabelClipped(new Rect(fr.x + 5, fr.y, fr.width - 8, fr.height), "No properties", Theme.TextDisabled, TextAlign.Left, 11); return; }
                            int cur = Array.IndexOf(names, node.GetString("prop")); if (cur < 0) cur = 0;
                            int ni = Gui.Dropdown(fr, names, cur, 0, "sg/param-prop");
                            if (ni != cur && ni >= 0 && ni < names.Length) { node.Set("prop", names[ni]); dirty = true; }
                        });
                        break;
                    }
                case "sample_tex":
                    {
                        var names = g.Properties.Where(p => p.IsTexture).Select(p => p.Name).ToArray();
                        RowLabel("Texture", 20f * k, fr =>
                        {
                            Field("sg/param-tex", fr);
                            if (names.Length == 0) { Gui.Box(fr, Gui.ColField, Gui.ColFieldBorder, 2f); Gui.LabelClipped(new Rect(fr.x + 5, fr.y, fr.width - 8, fr.height), "No Texture2D property", Theme.TextDisabled, TextAlign.Left, 11); return; }
                            int cur = Array.IndexOf(names, node.GetString("tex")); if (cur < 0) cur = 0;
                            int ni = Gui.Dropdown(fr, names, cur, 0, "sg/param-tex");
                            if (ni != cur && ni >= 0 && ni < names.Length) { node.Set("tex", names[ni]); dirty = true; }
                        });
                        break;
                    }
                case "const_float":
                    RowLabel("Value", 20f * k, fr =>
                    {
                        Field("sg/param-value", fr);
                        float v = node.GetFloat("value", 0.5f);
                        if (Gui.FloatField(fr, ref v, 0.01f, "0.###", "sg/param-value")) { node.Set("value", v); dirty = true; }
                    });
                    break;
                case "const_vec2":
                    RowLabel("X", 20f * k, fr => { Field("sg/param-x", fr); float v = node.GetFloat("x", 0.5f); if (Gui.FloatField(fr, ref v, 0.01f, "0.###", "sg/param-x")) { node.Set("x", v); dirty = true; } });
                    RowLabel("Y", 20f * k, fr => { Field("sg/param-y", fr); float v = node.GetFloat("y", 0.5f); if (Gui.FloatField(fr, ref v, 0.01f, "0.###", "sg/param-y")) { node.Set("y", v); dirty = true; } });
                    break;
                case "const_vec3":
                    RowLabel("X", 20f * k, fr => { Field("sg/param-x", fr); float v = node.GetFloat("x", 0.5f); if (Gui.FloatField(fr, ref v, 0.01f, "0.###", "sg/param-x")) { node.Set("x", v); dirty = true; } });
                    RowLabel("Y", 20f * k, fr => { Field("sg/param-y", fr); float v = node.GetFloat("y", 0.5f); if (Gui.FloatField(fr, ref v, 0.01f, "0.###", "sg/param-y")) { node.Set("y", v); dirty = true; } });
                    RowLabel("Z", 20f * k, fr => { Field("sg/param-z", fr); float v = node.GetFloat("z", 0.5f); if (Gui.FloatField(fr, ref v, 0.01f, "0.###", "sg/param-z")) { node.Set("z", v); dirty = true; } });
                    break;
                case "const_color":
                    RowLabel("Color", 20f * k, fr =>
                    {
                        Field("sg/param-color", fr);
                        var col = new Color(node.GetFloat("r", 1f), node.GetFloat("g", 1f), node.GetFloat("b", 1f), node.GetFloat("a", 1f));
                        if (Gui.ColorField(fr, ref col, true, "sg/param-color")) { node.Set("r", col.r); node.Set("g", col.g); node.Set("b", col.b); node.Set("a", col.a); dirty = true; }
                    });
                    break;
                default:
                    {
                        var hint = c.Row(44f * k);
                        SgWrapLabel(new Rect(hint.x, hint.y, hint.width, hint.height), "Connect values to its inputs on the canvas. Right-click the canvas to add constants, properties or math nodes.", Theme.TextDim, 10, 13f * k);
                        break;
                    }
            }
            c.Space(2f);
            var delR = c.Row(22f * k);
            if (Gui.Button(new Rect(delR.x, delR.y, 104f * k, 20f * k), "Delete Node", false, ButtonStyle.Normal, "sg/node-delete"))
            {
                g.RemoveNode(node.Id); app.ClearGraphSelection(); dirty = true;
            }
            if (dirty) app.MarkGraphDirty();
            return;
        }

        if (app.GraphSelectedEdge != null)
        {
            var e = app.GraphSelectedEdge;
            SectionTitle("Connection");
            c.Space(2f);
            var r1 = c.Row(18f * k);
            var fn = g.FindNode(e.From); var tn = g.FindNode(e.To);
            Gui.LabelClipped(new Rect(r1.x + 2, r1.y, r1.width - 4, r1.height), $"From: {ShaderGraphLibrary.NodeTitle(g, fn)}", Theme.Text, TextAlign.Left, 11);
            var r2 = c.Row(18f * k);
            Gui.LabelClipped(new Rect(r2.x + 2, r2.y, r2.width - 4, r2.height), $"To: {ShaderGraphLibrary.NodeTitle(g, tn)}", Theme.Text, TextAlign.Left, 11);
            c.Space(2f);
            var delR = c.Row(22f * k);
            if (Gui.Button(new Rect(delR.x, delR.y, 120f * k, 20f * k), "Delete Connection", false, ButtonStyle.Normal, "sg/edge-delete"))
            {
                g.RemoveEdge(e); app.ClearGraphSelection(); app.MarkGraphDirty();
            }
            return;
        }

        var prop = g.FindProperty(app.GraphSelectedProperty);
        if (prop != null)
        {
            SectionTitle("Property Settings");
            bool dirty = false;
            RowLabel("Name", 20f * k, fr =>
            {
                Field("sg/prop-name", fr);
                string nm = prop.Name;
                if (Gui.TextField(fr, ref nm, "Property name", "sg/prop-name"))
                {
                    if (SgRenameProperty(g, prop, nm)) { app.SelectGraphProperty(prop.Name); dirty = true; }
                }
            });
            RowLabel("Display", 20f * k, fr =>
            {
                Field("sg/prop-display", fr);
                string dp = prop.Display;
                if (Gui.TextField(fr, ref dp, "Display name", "sg/prop-display")) { prop.Display = dp ?? ""; dirty = true; }
            });
            RowLabel("Type", 20f * k, fr =>
            {
                Field("sg/prop-type", fr);
                int cur = Array.IndexOf(ShaderProperty.Types, prop.Type); if (cur < 0) cur = 0;
                int ni = Gui.Dropdown(fr, ShaderProperty.Types, cur, 0, "sg/prop-type");
                if (ni != cur && ni >= 0 && ni < ShaderProperty.Types.Length) { prop.Type = ShaderProperty.Types[ni]; dirty = true; }
            });
            switch (prop.Type)
            {
                case "Color":
                    RowLabel("Default", 20f * k, fr =>
                    {
                        Field("sg/prop-color", fr);
                        var col = prop.Color;
                        if (Gui.ColorField(fr, ref col, true, "sg/prop-color")) { prop.Color = col; dirty = true; }
                    });
                    break;
                case "Vector2":
                    RowLabel("Default", 20f * k, fr =>
                    {
                        float hw = (fr.width - 3f) / 2f;
                        float x = prop.Vector.x, y = prop.Vector.y;
                        Field("sg/prop-vx", new Rect(fr.x, fr.y, hw, fr.height));
                        Field("sg/prop-vy", new Rect(fr.x + hw + 3f, fr.y, hw, fr.height));
                        bool ch = false;
                        if (Gui.FloatField(new Rect(fr.x, fr.y, hw, fr.height), ref x, 0.01f, "0.##", "sg/prop-vx")) ch = true;
                        if (Gui.FloatField(new Rect(fr.x + hw + 3f, fr.y, hw, fr.height), ref y, 0.01f, "0.##", "sg/prop-vy")) ch = true;
                        if (ch) { prop.Vector = new Vector2(x, y); dirty = true; }
                    });
                    break;
                case "Texture2D":
                    {
                        var hint = c.Row(42f * k);
                        SgWrapLabel(new Rect(hint.x, hint.y, hint.width, hint.height), "Texture2D properties are assigned per material in the Material Inspector and can be sampled in any stage.", Theme.TextDim, 10, 13f * k);
                        break;
                    }
                default:
                    RowLabel("Default", 20f * k, fr =>
                    {
                        Field("sg/prop-float", fr);
                        float v = prop.Float;
                        if (Gui.FloatField(fr, ref v, 0.01f, "0.###", "sg/prop-float")) { prop.Float = v; dirty = true; }
                    });
                    RowLabel("Range", 20f * k, fr =>
                    {
                        float hw = (fr.width - 3f) / 2f;
                        float mn = prop.Min, mx = prop.Max;
                        Field("sg/prop-min", new Rect(fr.x, fr.y, hw, fr.height));
                        Field("sg/prop-max", new Rect(fr.x + hw + 3f, fr.y, hw, fr.height));
                        bool ch = false;
                        if (Gui.FloatField(new Rect(fr.x, fr.y, hw, fr.height), ref mn, 0.01f, "0.##", "sg/prop-min")) ch = true;
                        if (Gui.FloatField(new Rect(fr.x + hw + 3f, fr.y, hw, fr.height), ref mx, 0.01f, "0.##", "sg/prop-max")) ch = true;
                        if (ch) { prop.Min = mn; prop.Max = MathF.Max(mx, mn + 0.0001f); dirty = true; }
                    });
                    break;
            }
            c.Space(2f);
            var delR = c.Row(22f * k);
            if (Gui.Button(new Rect(delR.x, delR.y, 112f * k, 20f * k), "Delete Property", false, ButtonStyle.Normal, "sg/prop-delete"))
            {
                string name = prop.Name;
                g.Properties.Remove(prop);
                // remove nodes that referenced the deleted property so the graph stays valid in every stage
                foreach (var n in g.Nodes.ToList())
                    if ((n.Type == "property" && n.GetString("prop") == name) || (n.Type == "sample_tex" && n.GetString("tex") == name)) g.RemoveNode(n.Id);
                app.ClearGraphSelection();
                dirty = true;
            }
            if (dirty) app.MarkGraphDirty();
            return;
        }

        // default: graph overview
        SectionTitle("Graph");
        c.Space(2f);
        void Info(string label, string value)
        {
            var rr = c.Row(18f * k);
            Gui.Label(new Rect(rr.x + 2, rr.y, 74f * k, rr.height), label, Theme.TextDim, TextAlign.Left, 11);
            Gui.LabelClipped(new Rect(rr.x + 76f * k, rr.y, rr.width - 76f * k, rr.height), value, Theme.Text, TextAlign.Left, 11);
        }
        int fragCount = g.Nodes.Count(n => ShaderStages.Normalize(n.Stage) == ShaderStages.Fragment);
        int vertCount = g.Nodes.Count(n => ShaderStages.Normalize(n.Stage) == ShaderStages.Vertex);
        int lightCount = g.Nodes.Count(n => ShaderStages.Normalize(n.Stage) == ShaderStages.Light);
        int curCount = app.GraphStage == ShaderStages.Vertex ? vertCount : app.GraphStage == ShaderStages.Light ? lightCount : fragCount;
        Info("Asset", g.Name);
        Info("Stage", ShaderStages.Title(app.GraphStage) + " · " + curCount + " nodes");
        Info("Connections", g.Edges.Count.ToString());
        Info("Properties", g.Properties.Count.ToString());
        Info("Lighting", g.HasRenderMode(ShaderRenderModes.Unshaded) ? "Unshaded" : (g.HasCustomLight ? "Custom light stage" : "Built-in PBR"));
        c.Space(3f);

        // ---- Render Modes (Godot-style render_mode keywords)
        SectionTitle("Render Modes");
        void CheckRow(string id, string label, string mode)
        {
            var rr = c.Row(18f * k);
            if (id != null) _sgFields[id] = rr;
            bool on = g.HasRenderMode(mode);
            bool hov = Gui.Hover(rr);
            if (hov) D.Rect(rr, new Color(1, 1, 1, 0.06f), 2f);
            float bs = 12f * k;
            var box = new Rect(rr.x + 2, rr.center.y - bs * 0.5f, bs, bs);
            D.Rect(box, on ? Theme.Accent : Gui.ColField, 2f);
            D.Border(box, on ? Theme.AccentLine : Gui.ColFieldBorder, 2f, 1f);
            if (on)
            {
                D.Line(new Vector2(box.x + 2.5f, box.center.y), new Vector2(box.center.x - 0.5f, box.yMax - 3f), 1.8f, Color.white);
                D.Line(new Vector2(box.center.x - 0.5f, box.yMax - 3f), new Vector2(box.xMax - 2.5f, box.y + 3f), 1.8f, Color.white);
            }
            Gui.LabelClipped(new Rect(box.xMax + 6, rr.y, rr.width - bs - 10, rr.height), label, on ? Theme.Text : Theme.TextDim, TextAlign.Left, 11);
            if (hov && In.LeftPressed) { Gui.Pressed(rr); g.SetRenderMode(mode, !on); app.MarkGraphDirty(); }
        }
        CheckRow("sg/rm-unshaded", "Unshaded", ShaderRenderModes.Unshaded);
        CheckRow("sg/rm-ambient", "Ambient Light Disabled", ShaderRenderModes.AmbientLightDisabled);
        CheckRow("sg/rm-shadows", "Shadows Disabled", ShaderRenderModes.ShadowsDisabled);
        CheckRow("sg/rm-fog", "Fog Disabled", ShaderRenderModes.FogDisabled);
        CheckRow("sg/rm-depthtest", "Depth Test Disabled", ShaderRenderModes.DepthTestDisabled);

        void ModeDropdown(string id, string label, string[] names, string[] modes)
        {
            RowLabel(label, 20f * k, fr =>
            {
                Field(id, fr);
                int cur = 0;
                for (int i = 1; i < modes.Length; i++) if (g.HasRenderMode(modes[i])) cur = i;
                int ni = Gui.Dropdown(fr, names, cur, 0, id);
                if (ni != cur && ni >= 0 && ni < modes.Length)
                {
                    for (int i = 1; i < modes.Length; i++) g.SetRenderMode(modes[i], false);
                    if (modes[ni].Length > 0) g.SetRenderMode(modes[ni], true);
                    app.MarkGraphDirty();
                }
            });
        }
        ModeDropdown("sg/rm-cull", "Culling", new[] { "Material", "Cull Back", "Cull Front", "Both Faces" },
            new[] { "", ShaderRenderModes.CullBack, ShaderRenderModes.CullFront, ShaderRenderModes.CullDisabled });
        ModeDropdown("sg/rm-blend", "Blending", new[] { "Material / Mix", "Mix", "Add", "Subtract", "Multiply" },
            new[] { "", ShaderRenderModes.BlendMix, ShaderRenderModes.BlendAdd, ShaderRenderModes.BlendSub, ShaderRenderModes.BlendMul });
        ModeDropdown("sg/rm-depthdraw", "Depth Draw", new[] { "Opaque (default)", "Always", "Never" },
            new[] { "", ShaderRenderModes.DepthDrawAlways, ShaderRenderModes.DepthDrawNever });
        c.Space(2f);
        var rmHint = c.Row(28f * k);
        string rmText = g.RenderModes.Count > 0 ? "render_mode " + string.Join(", ", g.RenderModes) : "render_mode: default (lit PBR)";
        SgWrapLabel(new Rect(rmHint.x, rmHint.y, rmHint.width, rmHint.height), rmText, Theme.TextDim, 10, 12f * k);
        c.Space(2f);
        var hint1 = c.Row(40f * k);
        SgWrapLabel(new Rect(hint1.x, hint1.y, hint1.width, hint1.height), "Fragment: PBR surface · Vertex: mesh displacement · Light: per-light lighting (empty = built-in PBR).", Theme.TextDim, 10, 12f * k);
        c.Space(2f);
        if (Gui.Button(new Rect(c.Area.x, c.Y, 142f * k, 20f * k), "Create Material Asset", false, ButtonStyle.Normal, "sg/create-mat"))
        {
            var entry = AssetDatabase.GetEntry(app.GraphGuid);
            if (entry != null) app.CreateMaterialFromGraph(entry);
        }
        }
        SgSidebarBody();
        Gui.EndScroll("sg-sidebar", viewR);
    }
}
