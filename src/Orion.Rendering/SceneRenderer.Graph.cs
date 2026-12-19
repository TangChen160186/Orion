using System.Runtime.InteropServices;
using Orion.Assets;
using Silk.NET.WebGPU;

namespace Orion.Rendering;

/// <summary>Shader Graph support for SceneRenderer: compiles graph assets into GPU shader modules + pipeline variants
/// (Forward PBR with render_mode driven cull / blend / depth state, plus geometry passes for shadow / depth-only / selection mask
/// that follow the graph's Vertex stage displacement and alpha cutout) and feeds exposed graph properties (16 vec4 uniform slots)
/// and textures (3 slots) to the material bind group.</summary>
public sealed unsafe partial class SceneRenderer
{
    /// <summary>Resolved render state of a graph material (graph render_mode keywords + material flags).</summary>
    public struct GraphRenderConfig
    {
        public bool Unshaded, ShadowsDisabled, AmbientDisabled;
        public bool CullFixed;
        public CullMode Cull;
        public bool BlendFixed;
        public BlendKind Blend;
        public bool ForcedTransparent;
        public int DepthWrite;          // 0 = opaque default, 1 = always, 2 = never
        public bool DepthTestDisabled;
        public bool Cutout;
        public bool HasCustomVertex;
        /// <summary>Geometry passes (shadow / depth / selection mask) must run the graph's own vertex + cutout shader.</summary>
        public bool ForceGraphGeometry;
    }

    public static GraphRenderConfig BuildGraphConfig(ShaderGraphData g, MaterialData data)
    {
        var cfg = new GraphRenderConfig();
        bool doubleSided = data != null && data.DoubleSided;
        cfg.Cull = doubleSided ? CullMode.None : CullMode.Back;
        if (g != null)
        {
            cfg.Unshaded = g.HasRenderMode(ShaderRenderModes.Unshaded);
            cfg.ShadowsDisabled = g.HasRenderMode(ShaderRenderModes.ShadowsDisabled);
            cfg.AmbientDisabled = g.HasRenderMode(ShaderRenderModes.AmbientLightDisabled);
            if (g.HasRenderMode(ShaderRenderModes.CullDisabled)) { cfg.Cull = CullMode.None; cfg.CullFixed = true; }
            else if (g.HasRenderMode(ShaderRenderModes.CullFront)) { cfg.Cull = CullMode.Front; cfg.CullFixed = true; }
            else if (g.HasRenderMode(ShaderRenderModes.CullBack)) { cfg.Cull = CullMode.Back; cfg.CullFixed = true; }
            if (g.HasRenderMode(ShaderRenderModes.BlendAdd)) { cfg.Blend = BlendKind.Additive; cfg.BlendFixed = true; cfg.ForcedTransparent = true; }
            else if (g.HasRenderMode(ShaderRenderModes.BlendSub)) { cfg.Blend = BlendKind.Subtract; cfg.BlendFixed = true; cfg.ForcedTransparent = true; }
            else if (g.HasRenderMode(ShaderRenderModes.BlendMul)) { cfg.Blend = BlendKind.Multiply; cfg.BlendFixed = true; cfg.ForcedTransparent = true; }
            if (g.HasRenderMode(ShaderRenderModes.DepthDrawAlways)) cfg.DepthWrite = 1;
            else if (g.HasRenderMode(ShaderRenderModes.DepthDrawNever)) cfg.DepthWrite = 2;
            cfg.DepthTestDisabled = g.HasRenderMode(ShaderRenderModes.DepthTestDisabled);
            cfg.Cutout = data != null && (data.RenderingMode ?? "Opaque") == "Cutout";
            var vm = g.VertexMaster;
            cfg.HasCustomVertex = vm != null && g.Edges.Any(e => e.To == vm.Id);
            cfg.ForceGraphGeometry = cfg.HasCustomVertex || cfg.Cutout || cfg.CullFixed;
        }
        return cfg;
    }

    sealed class GraphShaderGpu
    {
        public string Guid = "", KeywordKey = "", WgslHash = "", Error = "", GeometryError = "";
        public int Version;
        public ShaderGraphData Graph;
        public GpuShader Module;        // GraphPBR (forward)
        public GpuShader ShadowModule;  // GraphShadow (shadow cascades + spot shadows)
        public GpuShader DepthModule;   // GraphDepth (depth-only + selection mask)
        public RenderPipeline* PbrOpaque, PbrTransparent, PbrOpaqueDS, PbrTransparentDS;
        public readonly Dictionary<int, IntPtr> Forward = new();
        public readonly Dictionary<int, IntPtr> ShadowPipes = new();
        public readonly Dictionary<int, IntPtr> DepthPipes = new();
        public readonly Dictionary<int, IntPtr> MaskPipes = new();
        public readonly Dictionary<int, IntPtr> PointShadowPipes = new();
        public bool GeometryReady => string.IsNullOrEmpty(GeometryError) && ShadowModule?.Module != null && DepthModule?.Module != null;
        public bool Ready => string.IsNullOrEmpty(Error) && Module?.Module != null && PbrOpaque != null && PbrTransparent != null && PbrOpaqueDS != null && PbrTransparentDS != null;
    }

    readonly Dictionary<string, GraphShaderGpu> _graphShaders = new();
    readonly Dictionary<string, GraphShaderGpu> _graphVariants = new();
    int _graphCompileSerial;

    static string HashText(string s)
    {
        ulong h = 1469598103934665603UL;
        for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
        return h.ToString("x16");
    }

    GraphShaderGpu GetGraphShader(string guid, string keywordKey = "")
    {
        if (!string.IsNullOrEmpty(keywordKey))
        {
            string vk = guid + "|" + keywordKey;
            if (_graphVariants.TryGetValue(vk, out var variant)) return variant;
            variant = CompileGraphShader(guid, keywordKey);
            _graphVariants[vk] = variant;
            return variant;
        }
        if (string.IsNullOrEmpty(guid)) return null;
        if (_graphShaders.TryGetValue(guid, out var gs)) return gs;
        gs = CompileGraphShader(guid);
        _graphShaders[guid] = gs;
        return gs;
    }

    GraphShaderGpu CompileGraphShader(string guid, string keywordKey = "")
    {
        var gs = new GraphShaderGpu { Guid = guid, KeywordKey = keywordKey ?? "", Graph = AssetDatabase.LoadShaderGraph(guid), Version = ++_graphCompileSerial };
        if (gs.Graph == null) { gs.Error = "Shader graph asset not found."; return gs; }
        string template = ShaderLibrary.GetRaw("GraphPBR") ?? "";
        var activeKw = string.IsNullOrEmpty(keywordKey) ? null : keywordKey.Split(',');
        var res = activeKw != null ? ShaderGraphCompiler.CompileVariant(gs.Graph, template, activeKw) : ShaderGraphCompiler.Compile(gs.Graph, template);
        if (!res.Ok) { gs.Error = res.ErrorText; Debug.LogError($"Shader Graph '{gs.Graph.Name}' compile error:\n{gs.Error}"); return gs; }
        string expanded = ShaderLibrary.ExpandText(res.Wgsl);
        gs.WgslHash = HashText(expanded) + ":" + expanded.Length;
        var sh = GpuFactory.CreateShader("Graph:" + gs.Graph.Name, expanded);
        gs.Module = sh;
        if (!string.IsNullOrEmpty(sh.Error) || sh.Module == null) { gs.Error = string.IsNullOrEmpty(sh.Error) ? "WGSL compilation failed." : sh.Error; return gs; }
        CompileGraphGeometry(gs);
        BuildGraphPipelines(gs);
        return gs;
    }

    /// <summary>Compiles the graph's vertex / fragment stages into the geometry-pass modules (shadow depth + depth / mask).</summary>
    void CompileGraphGeometry(GraphShaderGpu gs)
    {
        string err = "";
        var geomKw = string.IsNullOrEmpty(gs.KeywordKey) ? null : gs.KeywordKey.Split(',');
        string shadowTpl = ShaderLibrary.GetRaw("GraphShadow") ?? "";
        var sres = ShaderGraphCompiler.CompileGeometry(gs.Graph, shadowTpl, geomKw);
        if (!sres.Ok) err += "Shadow: " + sres.ErrorText;
        else
        {
            string exp = ShaderLibrary.ExpandText(sres.Wgsl);
            var sh = GpuFactory.CreateShader("GraphShadow:" + gs.Graph.Name, exp, logError: false);
            gs.ShadowModule = sh;
            if (!string.IsNullOrEmpty(sh.Error) || sh.Module == null) err += "Shadow WGSL: " + (string.IsNullOrEmpty(sh.Error) ? "compilation failed" : sh.Error) + "\n";
        }
        string depthTpl = ShaderLibrary.GetRaw("GraphDepth") ?? "";
        var dres = ShaderGraphCompiler.CompileGeometry(gs.Graph, depthTpl, geomKw);
        if (!dres.Ok) err += "Depth: " + dres.ErrorText;
        else
        {
            string exp = ShaderLibrary.ExpandText(dres.Wgsl);
            var sh = GpuFactory.CreateShader("GraphDepth:" + gs.Graph.Name, exp, logError: false);
            gs.DepthModule = sh;
            if (!string.IsNullOrEmpty(sh.Error) || sh.Module == null) err += "Depth WGSL: " + (string.IsNullOrEmpty(sh.Error) ? "compilation failed" : sh.Error) + "\n";
        }
        if (err.Length > 0)
        {
            gs.GeometryError = err;
            Debug.LogError($"Shader Graph '{gs.Graph.Name}' geometry pass compile error (built-in shadow / mask shaders will be used):\n{err}");
        }
    }

    static bool TryGetPipe(Dictionary<int, IntPtr> cache, int key, out RenderPipeline* pipe)
    {
        if (cache.TryGetValue(key, out var ip) && ip != IntPtr.Zero) { pipe = (RenderPipeline*)ip; return true; }
        pipe = null;
        return false;
    }

    static int ForwardKey(CullMode cull, BlendKind blend, bool depthWrite, bool depthTestDisabled)
    {
        int b = blend switch { BlendKind.Alpha => 1, BlendKind.Additive => 2, BlendKind.Multiply => 3, BlendKind.Subtract => 4, _ => 0 };
        return (int)cull | (b << 2) | ((depthWrite ? 1 : 0) << 5) | ((depthTestDisabled ? 1 : 0) << 6);
    }

    RenderPipeline* GetForwardPipeline(GraphShaderGpu gs, CullMode cull, BlendKind blend, bool depthWrite, bool depthTestDisabled, bool logError = false)
    {
        if (gs?.Module?.Module == null) return null;
        int key = ForwardKey(cull, blend, depthWrite, depthTestDisabled);
        if (TryGetPipe(gs.Forward, key, out var p)) return p;
        // opaque graph draws run after the shared depth prepass, so they use LessEqual (equal depth from the prepass passes)
        bool opaqueDepthWrite = depthWrite && blend == BlendKind.None;
        p = GpuFactory.CreateRasterPipeline($"Graph {gs.Graph.Name} Forward", gs.Module.Module, "vs_main", "fs_main", PL_Pbr, new[] { _meshLayout }, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            blend, cull, depthWrite: depthWrite, depthTest: true, depthCompare: depthTestDisabled ? CompareFunction.Always : (opaqueDepthWrite ? CompareFunction.LessEqual : CompareFunction.Less), logError: logError);
        if (p != null) gs.Forward[key] = (IntPtr)p;
        return p;
    }

    RenderPipeline* GetShadowPipeline(GraphShaderGpu gs, CullMode cull, bool cutout)
    {
        if (gs == null || !gs.GeometryReady) return null;
        int key = (int)cull | (cutout ? 4 : 0);
        if (TryGetPipe(gs.ShadowPipes, key, out var p)) return p;
        p = GpuFactory.CreateRasterPipeline($"Graph {gs.Graph.Name} Shadow{(cutout ? " Cutout" : "")}", gs.ShadowModule.Module, "vs_main", cutout ? "fs_cutout" : "", PL_GraphShadow,
            new[] { _meshLayout }, Array.Empty<TextureFormat>(), TextureFormat.Depth32float,
            cull: cull, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less, logError: false, keepFragmentWithNoTargets: cutout);
        if (p == null) { Debug.LogError($"Shader Graph '{gs.Graph.Name}' shadow pipeline failed: {GpuFactory.LastError}"); return null; }
        gs.ShadowPipes[key] = (IntPtr)p;
        return p;
    }

    RenderPipeline* GetDepthPipeline(GraphShaderGpu gs, CullMode cull, bool cutout)
    {
        if (gs == null || !gs.GeometryReady) return null;
        int key = (int)cull | (cutout ? 4 : 0);
        if (TryGetPipe(gs.DepthPipes, key, out var p)) return p;
        p = GpuFactory.CreateRasterPipeline($"Graph {gs.Graph.Name} Depth{(cutout ? " Cutout" : "")}", gs.DepthModule.Module, "vs_main", cutout ? "fs_cutout" : "", PL_GraphDepth,
            new[] { _meshLayout }, Array.Empty<TextureFormat>(), TextureFormat.Depth32float,
            cull: cull, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less, depthBias: true, biasSlope: 2.0f, biasConst: 6, logError: false, keepFragmentWithNoTargets: cutout);
        if (p == null) { Debug.LogError($"Shader Graph '{gs.Graph.Name}' depth pipeline failed: {GpuFactory.LastError}"); return null; }
        gs.DepthPipes[key] = (IntPtr)p;
        return p;
    }

    RenderPipeline* GetPointShadowPipeline(GraphShaderGpu gs, CullMode cull)
    {
        if (gs == null || !gs.GeometryReady) return null;
        int key = (int)cull;
        if (TryGetPipe(gs.PointShadowPipes, key, out var p)) return p;
        p = GpuFactory.CreateRasterPipeline($"Graph {gs.Graph.Name} PointShadow", gs.ShadowModule.Module, "vs_main", "fs_point", PL_GraphShadow,
            new[] { _meshLayout }, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.None, cull, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less, logError: false);
        if (p == null) { Debug.LogError($"Shader Graph '{gs.Graph.Name}' point shadow pipeline failed: {GpuFactory.LastError}"); return null; }
        gs.PointShadowPipes[key] = (IntPtr)p;
        return p;
    }

    RenderPipeline* GetMaskPipeline(GraphShaderGpu gs, CullMode cull)
    {
        if (gs == null || !gs.GeometryReady) return null;
        int key = (int)cull;
        if (TryGetPipe(gs.MaskPipes, key, out var p)) return p;
        p = GpuFactory.CreateRasterPipeline($"Graph {gs.Graph.Name} Selection Mask", gs.DepthModule.Module, "vs_main", "fs_mask", PL_GraphDepth,
            new[] { _meshLayout }, new[] { TextureFormat.R8Unorm }, null, BlendKind.None, cull, depthWrite: false, depthTest: false);
        if (p == null) { Debug.LogError($"Shader Graph '{gs.Graph.Name}' selection mask pipeline failed: {GpuFactory.LastError}"); return null; }
        gs.MaskPipes[key] = (IntPtr)p;
        return p;
    }

    void BuildGraphPipelines(GraphShaderGpu gs)
    {
        if (gs.Module?.Module == null) return;
        // base variants (opaque / alpha-blended × cull back / two-sided); render_mode specific variants are created on demand
        gs.PbrOpaque = GetForwardPipeline(gs, CullMode.Back, BlendKind.None, true, false, true);
        gs.PbrTransparent = GetForwardPipeline(gs, CullMode.Back, BlendKind.Alpha, false, false, true);
        gs.PbrOpaqueDS = GetForwardPipeline(gs, CullMode.None, BlendKind.None, true, false, true);
        gs.PbrTransparentDS = GetForwardPipeline(gs, CullMode.None, BlendKind.Alpha, false, false, true);
        if (gs.Error.Length == 0 && !gs.Ready)
            gs.Error = "Pipeline creation failed: " + (GpuFactory.LastError ?? "unknown error");
    }

    static void ReleasePipe(ref RenderPipeline* p)
    {
        if (p != null) { Gpu.Api.RenderPipelineRelease(p); p = null; }
    }

    void ReleaseGraphShader(GraphShaderGpu gs)
    {
        if (gs == null) return;
        // the four base variants alias entries in Forward, so only the dictionary owns them
        foreach (var ip in gs.Forward.Values) if (ip != IntPtr.Zero) Gpu.Api.RenderPipelineRelease((RenderPipeline*)ip);
        gs.PbrOpaque = gs.PbrTransparent = gs.PbrOpaqueDS = gs.PbrTransparentDS = null;
        foreach (var ip in gs.ShadowPipes.Values) if (ip != IntPtr.Zero) Gpu.Api.RenderPipelineRelease((RenderPipeline*)ip);
        foreach (var ip in gs.DepthPipes.Values) if (ip != IntPtr.Zero) Gpu.Api.RenderPipelineRelease((RenderPipeline*)ip);
        foreach (var ip in gs.MaskPipes.Values) if (ip != IntPtr.Zero) Gpu.Api.RenderPipelineRelease((RenderPipeline*)ip);
        foreach (var ip in gs.PointShadowPipes.Values) if (ip != IntPtr.Zero) Gpu.Api.RenderPipelineRelease((RenderPipeline*)ip);
        gs.Forward.Clear(); gs.ShadowPipes.Clear(); gs.DepthPipes.Clear(); gs.MaskPipes.Clear(); gs.PointShadowPipes.Clear();
        foreach (var sh in new[] { gs.Module, gs.ShadowModule, gs.DepthModule })
            if (sh?.Module != null) { Gpu.Api.ShaderModuleRelease(sh.Module); sh.Module = null; }
        gs.Module = null; gs.ShadowModule = null; gs.DepthModule = null;
    }

    /// <summary>Selects the forward pipeline for a draw item: compiled Shader Graph pipeline when available (respecting the graph's
    /// render_mode cull / blend / depth state), else built-in Standard. <paramref name="transparent"/> picks the blended variant.</summary>
    RenderPipeline* PickPbrPipeline(MaterialGpu m, bool transparent)
    {
        var g = m?.Graph;
        if (g != null && g.Ready)
        {
            var cfg = m.Cfg;
            var blend = !transparent ? BlendKind.None : (cfg.BlendFixed ? cfg.Blend : BlendKind.Alpha);
            bool depthWrite = cfg.DepthWrite == 2 ? false : (transparent ? cfg.DepthWrite == 1 : true);
            var p = GetForwardPipeline(g, cfg.Cull, blend, depthWrite, cfg.DepthTestDisabled);
            if (p != null) return p;
        }
        return transparent ? (m.DoubleSided ? _pbrTransparentDS : _pbrTransparent) : (m.DoubleSided ? _pbrOpaqueDS : _pbrOpaque);
    }

    /// <summary>Hash of everything a graph material contributes to its uniform buffer / texture bindings.</summary>
    static string GraphMaterialKey(GraphShaderGpu graph, MaterialData data)
    {
        var sb = new System.Text.StringBuilder(64);
        sb.Append(graph.Version).Append('|').Append(graph.WgslHash).Append('|');
        foreach (var p in graph.Graph.Properties)
        {
            if (p.IsTexture)
            {
                data.Textures.TryGetValue(p.Name, out var g);
                sb.Append(p.Name).Append('=').Append(g ?? "").Append(';');
            }
            else
            {
                var v = p.ValueOf(data);
                sb.Append(p.Name).Append('=').Append(v.x).Append(',').Append(v.y).Append(',').Append(v.z).Append(',').Append(v.w).Append(';');
            }
        }
        return sb.ToString();
    }

    /// <summary>Writes the exposed graph property values into GraphMaterialUniforms.custom[16] at byte offset 80.</summary>
    void WriteGraphUniforms(MaterialGpu mg, GraphShaderGpu graph, MaterialData data)
    {
        var custom = new Vector4[16];
        foreach (var p in graph.Graph.Properties)
        {
            if (p.IsTexture) continue;
            int slot = graph.Graph.UniformSlotOf(p.Name);
            if (slot < 0 || slot >= 16) continue;
            var v = p.ValueOf(data);
            switch (p.Type)
            {
                case "Color":
                    {
                        // colour properties are authored in sRGB (like the material colour picker) -> upload linear values
                        var lin = new Color(v.x, v.y, v.z, v.w).linearRgb;
                        custom[slot] = new Vector4(lin.x, lin.y, lin.z, v.w);
                        break;
                    }
                case "Vector2": custom[slot] = new Vector4(v.x, v.y, 0f, 0f); break;
                default: custom[slot] = new Vector4(v.x, 0f, 0f, 0f); break;
            }
        }
        var bytes = MemoryMarshal.AsBytes(custom.AsSpan());
        mg.Ubo.Write(bytes, 80);
    }

    /// <summary>Binds the textures assigned to the graph's Texture2D properties into the 3 material texture slots (white fallback).</summary>
    void AssignGraphTextures(MaterialGpu mg, GraphShaderGpu graph, MaterialData data)
    {
        var names = new List<string>(3);
        foreach (var p in graph.Graph.Properties) if (p.IsTexture) names.Add(p.Name);
        GpuTexture Slot(int slot)
        {
            if (slot >= names.Count) return _whiteSrgb;
            string guid = data.Textures.TryGetValue(names[slot], out var g) ? g : "";
            return GetTexture(guid, _whiteSrgb, true);
        }
        mg.AlbedoTex = Slot(0);
        mg.NormalTex = Slot(1);
        mg.OrmTex = Slot(2);
        mg.EmissiveTex = _whiteSrgb; // 4th material slot stays free for future graph texture stages
    }

    /// <summary>True when a material using this graph has been rendered and its shader module + PBR pipelines compiled successfully.</summary>
    public bool IsGraphShaderCompiled(string shaderGuid) => !string.IsNullOrEmpty(shaderGuid) && _graphShaders.TryGetValue(shaderGuid, out var gs) && gs.Ready;

    /// <summary>True when the graph's geometry-pass modules (shadow depth / depth-only / selection mask) compiled successfully.</summary>
    public bool IsGraphGeometryReady(string shaderGuid) => !string.IsNullOrEmpty(shaderGuid) && _graphShaders.TryGetValue(shaderGuid, out var gs) && gs.GeometryReady;

    /// <summary>Last geometry-pass compile error of a cached graph shader ("" when compiled OK or not compiled yet).</summary>
    public string GetGraphGeometryError(string shaderGuid) => !string.IsNullOrEmpty(shaderGuid) && _graphShaders.TryGetValue(shaderGuid, out var gs) ? gs.GeometryError : "";

    /// <summary>Last compile error of a cached graph shader ("" when compiled OK or not compiled yet).</summary>
    public string GetGraphShaderError(string shaderGuid)
    {
        if (string.IsNullOrEmpty(shaderGuid)) return "";
        if (_graphShaders.TryGetValue(shaderGuid, out var gs)) return gs.Ready ? "" : (string.IsNullOrEmpty(gs.Error) ? "Shader compilation failed." : gs.Error);
        return "";
    }

    /// <summary>Compiles a graph and validates its WGSL modules (forward + shadow/depth geometry passes) and forward pipelines on the
    /// GPU without caching anything. Returns "" when the graph is valid, otherwise the compiler / WGSL / pipeline error text.</summary>
    public string ValidateShaderGraph(ShaderGraphData graph)
    {
        if (graph == null) return "No shader graph loaded.";
        if (graph.ShaderType != ShaderTypes.Spatial) return ValidateSpecialGraph(graph);
        string template = ShaderLibrary.GetRaw("GraphPBR") ?? "";
        var res = ShaderGraphCompiler.Compile(graph, template);
        if (!res.Ok) return res.ErrorText;
        string expanded = ShaderLibrary.ExpandText(res.Wgsl);
        var sh = GpuFactory.CreateShader("Validate:" + graph.Name, expanded, logError: false);
        if (!string.IsNullOrEmpty(sh.Error) || sh.Module == null)
        {
            string err = string.IsNullOrEmpty(sh.Error) ? "WGSL compilation failed." : sh.Error;
            if (sh.Module != null) Gpu.Api.ShaderModuleRelease(sh.Module);
            return err;
        }
        string pipeErr = null;
        if (Initialized)
        {
            var meshVbs = new[] { _meshLayout };
            var targets = new[] { TextureFormat.Rgba16float };
            RenderPipeline* p1 = GpuFactory.CreateRasterPipeline("Validate Graph Opaque", sh.Module, "vs_main", "fs_main", PL_Pbr, meshVbs, targets, TextureFormat.Depth32float,
                BlendKind.None, CullMode.Back, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less, logError: false);
            if (p1 == null) pipeErr = GpuFactory.LastError ?? "Pipeline validation failed.";
            RenderPipeline* p2 = null, p3 = null;
            if (pipeErr == null)
            {
                p2 = GpuFactory.CreateRasterPipeline("Validate Graph Transparent", sh.Module, "vs_main", "fs_main", PL_Pbr, meshVbs, targets, TextureFormat.Depth32float,
                    BlendKind.Alpha, CullMode.Back, depthWrite: false, depthTest: true, depthCompare: CompareFunction.Less, logError: false);
                if (p2 == null) pipeErr = GpuFactory.LastError ?? "Transparent pipeline validation failed.";
            }
            if (pipeErr == null)
            {
                p3 = GpuFactory.CreateRasterPipeline("Validate Graph Opaque DS", sh.Module, "vs_main", "fs_main", PL_Pbr, meshVbs, targets, TextureFormat.Depth32float,
                    BlendKind.None, CullMode.None, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less, logError: false);
                if (p3 == null) pipeErr = GpuFactory.LastError ?? "Double-sided pipeline validation failed.";
            }
            if (p1 != null) Gpu.Api.RenderPipelineRelease(p1);
            if (p2 != null) Gpu.Api.RenderPipelineRelease(p2);
            if (p3 != null) Gpu.Api.RenderPipelineRelease(p3);
        }
        if (pipeErr == null) pipeErr = ValidateGraphGeometry(graph);
        Gpu.Api.ShaderModuleRelease(sh.Module);
        return pipeErr ?? "";
    }

    /// <summary>Validates the geometry-pass modules (GraphShadow / GraphDepth) for a graph; returns "" when both compile.</summary>
    string ValidateGraphGeometry(ShaderGraphData graph)
    {
        foreach (var name in new[] { "GraphShadow", "GraphDepth" })
        {
            string tpl = ShaderLibrary.GetRaw(name) ?? "";
            var res = ShaderGraphCompiler.CompileGeometry(graph, tpl);
            if (!res.Ok) return name + " compile error: " + res.ErrorText;
            string expanded = ShaderLibrary.ExpandText(res.Wgsl);
            var sh = GpuFactory.CreateShader("Validate " + name + ":" + graph.Name, expanded, logError: false);
            if (!string.IsNullOrEmpty(sh.Error) || sh.Module == null)
            {
                string err = string.IsNullOrEmpty(sh.Error) ? "WGSL compilation failed." : sh.Error;
                if (sh.Module != null) Gpu.Api.ShaderModuleRelease(sh.Module);
                return name + " WGSL: " + err;
            }
            Gpu.Api.ShaderModuleRelease(sh.Module);
        }
        return "";
    }
}
