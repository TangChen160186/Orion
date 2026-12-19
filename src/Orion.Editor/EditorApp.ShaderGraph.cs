using System.Text.Json.Nodes;
using Orion.Assets;
using Orion.Rendering;
using Orion.UI;

namespace Orion.Editor;

/// <summary>Editor state & actions for the Shader Graph workspace: active graph asset + stage tab, multi-selection & clipboard,
/// live compile status / generated WGSL, auto-save + undo, creating graphs / materials from graphs and opening the editor panel.</summary>
public sealed partial class EditorApp
{
    public ShaderGraphData GraphData { get; private set; }
    public string GraphGuid { get; private set; } = "";
    public bool GraphDirty { get; private set; }
    /// <summary>Active stage tab of the graph editor: "fragment", "vertex" or "light" (Godot VisualShader-style functions).</summary>
    public string GraphStage { get; private set; } = ShaderStages.Fragment;
    /// <summary>World-space coordinates shown at the center of the graph canvas and the zoom factor (0.5 .. 1.75) for the active stage.</summary>
    public float GraphPanX, GraphPanY, GraphZoom = 1f;
    public bool GraphNeedsFrame { get; set; } = true;
    /// <summary>Whether the generated-WGSL code preview pane is open at the bottom of the Shader Graph editor.</summary>
    public bool GraphShowCode { get; set; }
    /// <summary>True when the Shader Graph panel is visible/active and the pointer is over it (keyboard shortcuts belong to the graph).</summary>
    public bool ShaderGraphFocused => GraphData != null && Dock.TryGetPanelContentRect("shadergraph", out var r, true) && r.Contains(Input.MousePos);
    readonly Dictionary<string, (float panX, float panY, float zoom, bool needsFrame)> _graphViews = new();

    // selection: multi-select set + primary node (last selected) + edge / property selection
    public readonly HashSet<int> GraphSelectedNodes = new();
    public int GraphSelectedNode { get; private set; } = -1;
    public ShaderEdge GraphSelectedEdge { get; private set; }
    public string GraphSelectedProperty { get; private set; } = "";
    public int GraphSelectionCount => GraphSelectedNodes.Count;

    public string GraphCompileInfo { get; private set; } = "";
    /// <summary>Expanded WGSL of the last successful compile (shown by the editor's WGSL code preview pane).</summary>
    public string GraphGeneratedWgsl { get; private set; } = "";
    string _graphCompilerError = "", _graphGpuError = "", _graphBaselineJson = "";
    string _graphClipboard = "";

    /// <summary>Combined compile status of the active graph: node-graph compiler errors take precedence over GPU validation errors.</summary>
    public string GraphCompileError => !string.IsNullOrEmpty(_graphCompilerError) ? _graphCompilerError : _graphGpuError;
    public bool GraphCompileOk => GraphData != null && string.IsNullOrEmpty(GraphCompileError);
    public bool HasGraphClipboard => !string.IsNullOrEmpty(_graphClipboard);

    public static string GraphJson(ShaderGraphData g) => g.ToJson().ToJsonString(IndentOpts);

    // ================================================================== selection
    public void SelectGraphNode(int id)
    {
        GraphSelectedNodes.Clear(); GraphSelectedNode = -1;
        GraphSelectedEdge = null; GraphSelectedProperty = "";
        if (id >= 0 && GraphData != null && GraphData.FindNode(id) != null) { GraphSelectedNodes.Add(id); GraphSelectedNode = id; }
    }
    /// <summary>Shift / Ctrl click: toggles a node in the multi-selection.</summary>
    public void ToggleGraphNodeSelection(int id)
    {
        if (GraphData?.FindNode(id) == null) return;
        GraphSelectedEdge = null; GraphSelectedProperty = "";
        if (!GraphSelectedNodes.Add(id))
        {
            GraphSelectedNodes.Remove(id);
            if (GraphSelectedNode == id) GraphSelectedNode = GraphSelectedNodes.Count > 0 ? GraphSelectedNodes.Max() : -1;
        }
        else GraphSelectedNode = id;
    }
    public void SelectGraphNodes(IEnumerable<int> ids, bool additive)
    {
        if (!additive) ClearGraphSelection();
        if (GraphData == null) return;
        foreach (var id in ids)
        {
            if (GraphData.FindNode(id) == null) continue;
            GraphSelectedNodes.Add(id);
            GraphSelectedNode = id;
        }
        if (GraphSelectedNodes.Count > 0) { GraphSelectedEdge = null; GraphSelectedProperty = ""; }
    }
    public void SelectGraphEdge(ShaderEdge edge)
    {
        GraphSelectedNodes.Clear(); GraphSelectedNode = -1;
        GraphSelectedEdge = edge; GraphSelectedProperty = "";
    }
    public void SelectGraphProperty(string propName)
    {
        GraphSelectedNodes.Clear(); GraphSelectedNode = -1; GraphSelectedEdge = null;
        GraphSelectedProperty = propName ?? "";
    }
    public void ClearGraphSelection()
    {
        GraphSelectedNodes.Clear(); GraphSelectedNode = -1; GraphSelectedEdge = null; GraphSelectedProperty = "";
    }

    public void SetGraphStage(string stage)
    {
        stage = ShaderStages.Normalize(stage);
        if (stage == GraphStage) return;
        if (GraphData != null)
        {
            // make sure the stage output node exists when switching (older graphs may lack a Light Output)
            bool added = false;
            if (stage == ShaderStages.Vertex && GraphData.VertexMaster == null) { GraphData.EnsureVertexMaster(); added = true; }
            else if (stage == ShaderStages.Light && GraphData.LightMaster == null) { GraphData.EnsureLightMaster(); added = true; }
            if (added) MarkGraphDirty();
        }
        SaveGraphView();
        GraphStage = stage;
        if (_graphViews.TryGetValue(stage, out var v))
        {
            GraphPanX = v.panX; GraphPanY = v.panY; GraphZoom = v.zoom; GraphNeedsFrame = v.needsFrame;
        }
        else { GraphPanX = 0; GraphPanY = 0; GraphZoom = 1f; GraphNeedsFrame = true; }
        // nodes belong to a single stage: clear the node / edge selection when switching
        GraphSelectedNodes.Clear(); GraphSelectedNode = -1; GraphSelectedEdge = null;
    }
    void SaveGraphView() => _graphViews[GraphStage] = (GraphPanX, GraphPanY, GraphZoom, GraphNeedsFrame);

    // ================================================================== open / load / save
    /// <summary>Loads a graph asset into the editor state without touching the dock layout (used by layout restore).</summary>
    public void LoadGraphForEditing(string guid)
    {
        var entry = AssetDatabase.GetEntry(guid);
        if (entry == null || entry.Kind != AssetKind.Shader) return;
        var g = AssetDatabase.LoadShaderGraph(guid);
        if (g == null) return;
        GraphData = g; GraphGuid = guid;
        GraphStage = ShaderStages.Fragment;
        _graphViews.Clear();
        GraphSelectedNodes.Clear(); GraphSelectedNode = -1; GraphSelectedEdge = null; GraphSelectedProperty = "";
        GraphPanX = 0; GraphPanY = 0; GraphZoom = 1f; GraphNeedsFrame = true;
        _graphBaselineJson = GraphJson(g);
        _graphGpuError = "";
        GraphDirty = false;
        RefreshGraphCompileInfo();
    }

    public void OpenShaderGraph(AssetEntry e) => OpenShaderGraph(e?.Guid);

    public void OpenShaderGraph(string guid)
    {
        var entry = AssetDatabase.GetEntry(guid);
        if (entry == null || entry.Kind != AssetKind.Shader) return;
        if (GraphGuid != guid)
        {
            LoadGraphForEditing(guid);
            if (GraphData == null) return;
            ValidateActiveGraph();
        }
        Dock.OpenPanel("shadergraph");
        Dock.Activate("shadergraph");
        ProjectSelected = entry;
    }

    public void CloseShaderGraph()
    {
        if (GraphDirty) SaveGraphIfDirty();
        GraphData = null; GraphGuid = ""; GraphDirty = false;
        GraphSelectedNodes.Clear(); GraphSelectedNode = -1; GraphSelectedEdge = null; GraphSelectedProperty = "";
        _graphCompilerError = _graphGpuError = GraphCompileInfo = GraphGeneratedWgsl = ""; _graphBaselineJson = "";
        _graphViews.Clear(); GraphStage = ShaderStages.Fragment;
    }

    public void MarkGraphDirty()
    {
        GraphDirty = true;
        _graphGpuError = "";
    }

    /// <summary>Recompiles the graph to WGSL (string only, cheap) and refreshes the live status + generated code preview.</summary>
    public void RefreshGraphCompileInfo()
    {
        if (GraphData == null) { _graphCompilerError = ""; GraphCompileInfo = ""; GraphGeneratedWgsl = ""; return; }
        ShaderGraphCompileResult res;
        if (GraphData.ShaderType == ShaderTypes.Post) res = ShaderGraphCompiler.CompilePost(GraphData, ShaderLibrary.GetRaw("PostGraph") ?? "");
        else if (GraphData.ShaderType == ShaderTypes.Sky) res = ShaderGraphCompiler.CompileSky(GraphData, ShaderLibrary.GetRaw("SkyGraph") ?? "");
        else res = ShaderGraphCompiler.Compile(GraphData, ShaderLibrary.GetRaw("GraphPBR") ?? "");
        if (!res.Ok) { _graphCompilerError = res.ErrorText; GraphCompileInfo = ""; GraphGeneratedWgsl = ""; return; }
        _graphCompilerError = "";
        string expanded = ShaderLibrary.ExpandText(res.Wgsl);
        GraphGeneratedWgsl = expanded;
        int lines = expanded.Split('\n').Length;
        int fragNodes = GraphData.Nodes.Count(n => ShaderStages.Normalize(n.Stage) == ShaderStages.Fragment);
        int vertNodes = GraphData.Nodes.Count(n => ShaderStages.Normalize(n.Stage) == ShaderStages.Vertex);
        int lightNodes = GraphData.Nodes.Count(n => ShaderStages.Normalize(n.Stage) == ShaderStages.Light);
        GraphCompileInfo = GraphData.ShaderType == ShaderTypes.Spatial
            ? $"{res.NodeCount} nodes ({fragNodes}F · {vertNodes}V · {lightNodes}L) · {res.EdgeCount} connections · {lines} WGSL lines · {res.EmittedNodes} evaluated"
            : $"{GraphData.ShaderType} graph · {res.NodeCount} nodes · {res.EdgeCount} connections · {lines} WGSL lines · {res.EmittedNodes} evaluated";
    }

    /// <summary>Recompiles and validates the graph on the GPU (module + PBR pipeline variants).</summary>
    public void ValidateActiveGraph()
    {
        RefreshGraphCompileInfo();
        if (GraphData == null) { _graphGpuError = ""; return; }
        if (!string.IsNullOrEmpty(_graphCompilerError)) { _graphGpuError = ""; return; }
        _graphGpuError = Renderer?.ValidateShaderGraph(GraphData) ?? "";
        if (!string.IsNullOrEmpty(_graphGpuError)) Debug.LogError($"Shader Graph '{GraphData.Name}' GPU validation failed:\n{_graphGpuError}");
    }

    /// <summary>Writes the active graph asset (if edited), records an undo step and invalidates the renderer's compiled shader.</summary>
    public void SaveGraphIfDirty()
    {
        if (!GraphDirty || GraphData == null || string.IsNullOrEmpty(GraphGuid)) return;
        GraphDirty = false;
        string after = GraphJson(GraphData);
        AssetDatabase.SaveShaderGraph(GraphGuid, GraphData); // fires Imported -> renderer invalidates the compiled graph pipelines
        if (after != _graphBaselineJson)
        {
            PushAssetUndo(UndoKind.ShaderGraph, GraphGuid, _graphBaselineJson, after, "Edit Shader Graph");
            _graphBaselineJson = after;
        }
        ValidateActiveGraph();
    }

    /// <summary>Explicit save (Ctrl+S): always writes the graph asset and validates it.</summary>
    public void SaveGraphNow()
    {
        if (GraphData == null || string.IsNullOrEmpty(GraphGuid)) return;
        GraphDirty = true;
        SaveGraphIfDirty();
    }

    /// <summary>Called when the edited graph asset changes on disk (undo / external write): reloads it into the editor.</summary>
    public void ReloadActiveGraphFromDisk()
    {
        if (string.IsNullOrEmpty(GraphGuid)) return;
        var g = AssetDatabase.LoadShaderGraph(GraphGuid);
        if (g == null) return;
        GraphData = g;
        GraphSelectedNodes.RemoveWhere(id => g.FindNode(id) == null);
        if (GraphSelectedNode >= 0 && g.FindNode(GraphSelectedNode) == null) GraphSelectedNode = GraphSelectedNodes.Count > 0 ? GraphSelectedNodes.Max() : -1;
        if (GraphSelectedEdge != null && !g.Edges.Any(e => e.From == GraphSelectedEdge.From && e.FromPort == GraphSelectedEdge.FromPort && e.To == GraphSelectedEdge.To && e.ToPort == GraphSelectedEdge.ToPort)) GraphSelectedEdge = null;
        if (!string.IsNullOrEmpty(GraphSelectedProperty) && g.FindProperty(GraphSelectedProperty) == null) GraphSelectedProperty = "";
        _graphBaselineJson = GraphJson(g);
        GraphDirty = false; _graphGpuError = "";
        ValidateActiveGraph();
    }

    // ================================================================== node / clipboard actions
    public ShaderNode AddGraphNode(string type, float worldX, float worldY, string stage = null)
    {
        var g = GraphData; if (g == null) return null;
        var n = g.AddNode(type, worldX, worldY, stage ?? GraphStage);
        ShaderGraphLibrary.InitNodeParams(g, n);
        MarkGraphDirty();
        return n;
    }

    string BuildGraphClipboard(out float originX, out float originY)
    {
        originX = originY = 0f;
        var g = GraphData; if (g == null) return null;
        var sel = GraphSelectedNodes.Where(id => { var n = g.FindNode(id); return n != null && !g.IsStageOutput(n); }).ToList();
        if (sel.Count == 0) return null;
        originX = sel.Min(id => g.FindNode(id).X); originY = sel.Min(id => g.FindNode(id).Y);
        var root = new JsonObject { ["stage"] = GraphStage };
        var nodes = new JsonArray();
        foreach (var id in sel)
        {
            var n = g.FindNode(id);
            var o = new JsonObject { ["id"] = n.Id, ["type"] = n.Type, ["x"] = n.X - originX, ["y"] = n.Y - originY, ["params"] = (JsonObject)(n.Params?.DeepClone() ?? new JsonObject()) };
            nodes.Add(o);
        }
        root["nodes"] = nodes;
        var edges = new JsonArray();
        var selSet = new HashSet<int>(sel);
        foreach (var e in g.Edges)
            if (selSet.Contains(e.From) && selSet.Contains(e.To))
                edges.Add(new JsonObject { ["from"] = e.From, ["fromPort"] = e.FromPort, ["to"] = e.To, ["toPort"] = e.ToPort });
        root["edges"] = edges;
        return root.ToJsonString();
    }

    /// <summary>Pastes a clipboard JSON at the given world origin (top-left of the copied nodes); selects the pasted nodes.</summary>
    List<int> PasteGraphClipboardJson(string json, float worldX, float worldY)
    {
        var result = new List<int>();
        var g = GraphData; if (g == null || string.IsNullOrEmpty(json)) return result;
        JsonObject root;
        try { root = JsonNode.Parse(json) as JsonObject; } catch { return result; }
        if (root == null) return result;
        string stage = ShaderStages.Normalize((string)root["stage"] ?? GraphStage);
        if (stage != GraphStage) SetGraphStage(stage);
        var map = new Dictionary<int, int>();
        if (root["nodes"] is JsonArray nodes)
        {
            foreach (var nn in nodes)
            {
                if (nn is not JsonObject no) continue;
                int oldId = no["id"] != null ? (int)no["id"] : -1;
                string type = (string)no["type"] ?? "";
                if (oldId < 0 || !ShaderGraphLibrary.Exists(type) || type == ShaderGraphData.MasterType || type == ShaderGraphData.VertexMasterType) continue;
                float x = no["x"] != null ? (float)no["x"] : 0f, y = no["y"] != null ? (float)no["y"] : 0f;
                var created = g.AddNode(type, worldX + x, worldY + y, stage);
                if (no["params"] is JsonObject po) foreach (var kv in po) created.Params[kv.Key] = kv.Value?.DeepClone();
                ShaderGraphLibrary.InitNodeParamsForMissing(g, created);
                map[oldId] = created.Id;
                result.Add(created.Id);
            }
        }
        if (root["edges"] is JsonArray edges)
        {
            foreach (var en in edges)
            {
                if (en is not JsonObject eo) continue;
                int from = eo["from"] != null ? (int)eo["from"] : -1, to = eo["to"] != null ? (int)eo["to"] : -1;
                if (!map.TryGetValue(from, out var nf) || !map.TryGetValue(to, out var nt)) continue;
                int fp = eo["fromPort"] != null ? (int)eo["fromPort"] : 0, tp = eo["toPort"] != null ? (int)eo["toPort"] : 0;
                g.Connect(nf, fp, nt, tp);
            }
        }
        if (result.Count > 0)
        {
            SelectGraphNodes(result, false);
            MarkGraphDirty();
        }
        return result;
    }

    public void CopyGraphSelection()
    {
        string json = BuildGraphClipboard(out _, out _);
        if (!string.IsNullOrEmpty(json)) _graphClipboard = json;
    }

    public void DeleteGraphSelection()
    {
        var g = GraphData; if (g == null) return;
        bool changed = false;
        if (GraphSelectedEdge != null)
        {
            g.RemoveEdge(GraphSelectedEdge);
            GraphSelectedEdge = null;
            changed = true;
        }
        foreach (var id in GraphSelectedNodes.ToList())
        {
            var n = g.FindNode(id);
            if (n == null || g.IsStageOutput(n)) continue;
            g.RemoveNode(id); changed = true;
        }
        if (GraphSelectedNodes.Count > 0)
        {
            GraphSelectedNodes.RemoveWhere(id => g.FindNode(id) == null);
            if (GraphSelectedNode >= 0 && g.FindNode(GraphSelectedNode) == null) GraphSelectedNode = GraphSelectedNodes.Count > 0 ? GraphSelectedNodes.Max() : -1;
        }
        if (changed) MarkGraphDirty();
    }

    public void CutGraphSelection()
    {
        CopyGraphSelection();
        DeleteGraphSelection();
    }

    public List<int> PasteGraphClipboard(float worldX, float worldY) => PasteGraphClipboardJson(_graphClipboard, worldX, worldY);

    public void DuplicateGraphSelection()
    {
        string json = BuildGraphClipboard(out float ox, out float oy);
        if (json == null) return;
        PasteGraphClipboardJson(json, ox + 24f, oy + 24f);
    }

    public void SelectAllGraphNodes()
    {
        var g = GraphData; if (g == null) return;
        var ids = g.Nodes.Where(n => ShaderStages.Normalize(n.Stage) == GraphStage).Select(n => n.Id).ToList();
        SelectGraphNodes(ids, false);
    }

    // ================================================================== creation actions
    public void CreateNewShaderGraph()
    {
        Directory.CreateDirectory(Path.Combine(ProjectRoot, "Assets", "Shaders"));
        string rel = UniqueAssetPath("Assets/Shaders", "New Shader Graph", ".shadergraph");
        var graph = ShaderGraphLibrary.CreateDefaultGraph(Path.GetFileNameWithoutExtension(rel));
        var entry = AssetDatabase.CreateShaderGraph(rel, graph);
        ProjectFolder = "Assets/Shaders";
        OpenShaderGraph(entry);
        SelectAsset(entry);
        Debug.Log("Created Shader Graph: " + rel);
    }

    public AssetEntry CreateMaterialFromGraph(AssetEntry graphEntry)
    {
        if (graphEntry == null || graphEntry.Kind != AssetKind.Shader) return null;
        var g = AssetDatabase.LoadShaderGraph(graphEntry.Guid);
        if (g == null) return null;
        Directory.CreateDirectory(Path.Combine(ProjectRoot, "Assets", "Materials"));
        string rel = UniqueAssetPath("Assets/Materials", graphEntry.Name, ".mat");
        var data = new MaterialData { Name = Path.GetFileNameWithoutExtension(rel), Shader = graphEntry.Guid };
        var e = AssetDatabase.CreateMaterial(rel, data);
        ProjectFolder = "Assets/Materials";
        OpenAssetInspector(e);
        Debug.Log("Created Material '" + e.Name + "' from Shader Graph '" + graphEntry.Name + "'");
        return e;
    }
}
