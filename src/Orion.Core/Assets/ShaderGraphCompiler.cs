using System.Globalization;
using System.Text;

namespace Orion;

public sealed class ShaderGraphCompileResult
{
    /// <summary>WGSL source with the graph code injected into the template; still contains #include directives to be expanded.</summary>
    public string Wgsl;
    public readonly List<string> Errors = new();
    public readonly List<string> Warnings = new();
    public int NodeCount, EdgeCount, EmittedNodes;
    public bool Ok => Errors.Count == 0 && !string.IsNullOrEmpty(Wgsl);
    public string ErrorText => string.Join("\n", Errors);
}

/// <summary>
/// Compiles a <see cref="ShaderGraphData"/> into WGSL by evaluating the node graphs that feed the stage outputs
/// (Fragment / Vertex / Light, Godot VisualShader-style functions) and injecting the generated straight-line code into the
/// GraphPBR.wgsl template (or the geometry-pass templates via <see cref="CompileGeometry"/>). Values flow as
/// f32 / vec2f / vec3f / vec4f with automatic Unity-style promotion (Float broadcasts to vectors, Vec4 drops alpha into Vec3, etc.).
/// </summary>
public static class ShaderGraphCompiler
{
    public const string CodeMarker = "//@@GRAPH_CODE@@";
    public const string VertexCodeMarker = "//@@VERTEX_CODE@@";
    public const string ConstsMarker = "//@@GRAPH_CONSTS@@";
    public const string FunctionsMarker = "//@@FUNCTIONS@@";
    public const string LightBeginMarker = "//@@CUSTOM_LIGHT_BEGIN@@";
    public const string LightEndMarker = "//@@CUSTOM_LIGHT_END@@";

    public static string WgslType(ShaderPortType t) => t switch
    {
        ShaderPortType.Vec2 => "vec2f",
        ShaderPortType.Vec3 => "vec3f",
        ShaderPortType.Vec4 => "vec4f",
        _ => "f32",
    };

    public static string Lit(float v)
    {
        if (!float.IsFinite(v)) v = 0f;
        string s = v.ToString("0.0######", CultureInfo.InvariantCulture);
        return s == "-0.0" ? "0.0" : s;
    }

    static string OneOf(ShaderPortType t) => t switch
    {
        ShaderPortType.Vec2 => "vec2f(1.0)",
        ShaderPortType.Vec3 => "vec3f(1.0)",
        ShaderPortType.Vec4 => "vec4f(1.0)",
        _ => "1.0",
    };

    /// <summary>Converts a WGSL expression between port types using the graph's implicit promotion rules.</summary>
    public static string Coerce(string expr, ShaderPortType from, ShaderPortType to)
    {
        if (from == ShaderPortType.Dynamic) from = ShaderPortType.Float;
        if (to == ShaderPortType.Dynamic) to = ShaderPortType.Float;
        if (from == to) return expr;
        return to switch
        {
            ShaderPortType.Float => $"({expr}).x",
            ShaderPortType.Vec2 => from switch
            {
                ShaderPortType.Float => $"vec2f({expr})",
                _ => $"({expr}).xy",
            },
            ShaderPortType.Vec3 => from switch
            {
                ShaderPortType.Float => $"vec3f({expr})",
                ShaderPortType.Vec2 => $"vec3f({expr}, 0.0)",
                _ => $"({expr}).xyz",
            },
            ShaderPortType.Vec4 => from switch
            {
                ShaderPortType.Float => $"vec4f({expr})",
                ShaderPortType.Vec2 => $"vec4f({expr}, 0.0, 1.0)",
                ShaderPortType.Vec3 => $"vec4f({expr}, 1.0)",
                _ => expr,
            },
            _ => expr,
        };
    }

    /// <summary>Sanitized WGSL identifier fragment for a graph keyword name.</summary>
    public static string KeywordId(string keyword)
    {
        var sb = new StringBuilder();
        foreach (char c in keyword ?? "")
        {
            if (char.IsLetterOrDigit(c) || c == '_') sb.Append(char.ToUpperInvariant(c));
            else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
        }
        return sb.Length > 0 && char.IsDigit(sb[0]) ? "K_" + sb : sb.ToString();
    }

    /// <summary>Compile-time keyword constants (GRAPH_KW_*) for the active keyword set of a material variant.</summary>
    static string BuildKeywordConsts(ShaderGraphData g, IReadOnlyCollection<string> activeKeywords)
    {
        var sb = new StringBuilder();
        foreach (var kw in g.Keywords)
        {
            bool on = activeKeywords != null && activeKeywords.Contains(kw);
            sb.Append("const GRAPH_KW_").Append(KeywordId(kw)).Append(": bool = ").Append(on ? "true" : "false").Append(";\n");
        }
        return sb.ToString();
    }

    /// <summary>render_mode keywords + graph keyword constants -> WGSL module-scope constants consumed by the templates.</summary>
    static string BuildGraphConsts(ShaderGraphData g, IReadOnlyCollection<string> activeKeywords)
    {
        static string B(bool v) => v ? "true" : "false";
        bool unshaded = g.HasRenderMode(ShaderRenderModes.Unshaded);
        var sb = new StringBuilder();
        sb.Append("// render_mode constants\n");
        sb.Append("const GRAPH_UNSHADED: bool = ").Append(B(unshaded)).Append(";\n");
        sb.Append("const GRAPH_SHADOWS_DISABLED: bool = ").Append(B(g.HasRenderMode(ShaderRenderModes.ShadowsDisabled))).Append(";\n");
        sb.Append("const GRAPH_AMBIENT_DISABLED: bool = ").Append(B(g.HasRenderMode(ShaderRenderModes.AmbientLightDisabled))).Append(";\n");
        sb.Append("const GRAPH_FOG_DISABLED: bool = ").Append(B(g.HasRenderMode(ShaderRenderModes.FogDisabled))).Append(";\n");
        sb.Append(BuildKeywordConsts(g, activeKeywords));
        return sb.ToString();
    }

    /// <summary>Replaces the region between the custom-light markers with <paramref name="replacement"/>; when null the marker lines
    /// are stripped and the built-in PBR block between them is kept byte-for-byte.</summary>
    static string ApplyLightRegion(string template, string replacement)
    {
        int b = template.IndexOf(LightBeginMarker, StringComparison.Ordinal);
        int e = template.IndexOf(LightEndMarker, StringComparison.Ordinal);
        if (b < 0 || e < b) return template;
        int lineStart = template.LastIndexOf('\n', b) + 1;
        int afterEnd = e + LightEndMarker.Length;
        int nl = template.IndexOf('\n', afterEnd);
        afterEnd = nl < 0 ? template.Length : nl + 1;
        if (replacement != null)
            return template[..lineStart] + replacement + template[afterEnd..];
        // strip the two marker lines, keeping everything else (built-in PBR loop) untouched
        string block = template.Substring(lineStart, afterEnd - lineStart);
        foreach (var marker in new[] { LightBeginMarker, LightEndMarker })
        {
            int i = block.IndexOf(marker, StringComparison.Ordinal);
            if (i < 0) continue;
            int ls = block.LastIndexOf('\n', i) + 1;
            int le = block.IndexOf('\n', i);
            block = le < 0 ? block.Remove(ls) : block.Remove(ls, le - ls + 1);
        }
        return template[..lineStart] + block + template[afterEnd..];
    }

    /// <summary>Compiles a spatial graph into the main Forward+ PBR template (Fragment / Vertex / Light stages + render_mode consts).</summary>
    public static ShaderGraphCompileResult Compile(ShaderGraphData graph, string template) => CompileInternal(graph, template, false, null);

    /// <summary>Compiles a spatial graph variant with the given active keyword set (GRAPH_KW_* constants).</summary>
    public static ShaderGraphCompileResult CompileVariant(ShaderGraphData graph, string template, IReadOnlyCollection<string> activeKeywords) => CompileInternal(graph, template, false, activeKeywords);

    /// <summary>Compiles only the Vertex / Fragment stages into a geometry-pass template (shadow depth, depth-only, selection mask).
    /// The template must contain the graph-code and vertex-code markers; the Light stage and render_mode constants are not injected.</summary>
    public static ShaderGraphCompileResult CompileGeometry(ShaderGraphData graph, string template, IReadOnlyCollection<string> activeKeywords = null) => CompileInternal(graph, template, true, activeKeywords);

    static readonly HashSet<string> s_OutputCommonNodes = new()
    {
        "time", "keyword_bool", "custom_function", "const_float", "const_vec2", "const_vec3", "const_color",
        "add", "subtract", "multiply", "divide", "power", "minimum", "maximum", "lerp",
        "saturate", "oneminus", "negate", "abs", "sin", "cos", "fract", "floor",
        "normalize", "dot", "length", "split", "combine",
    };

    /// <summary>Compiles a post-processing graph ("shaderType": "post") into PostGraph.wgsl.</summary>
    public static ShaderGraphCompileResult CompilePost(ShaderGraphData graph, string template, IReadOnlyCollection<string> activeKeywords = null) =>
        CompileOutput(graph, template, ShaderGraphData.PostMasterType, "postOut", "post", activeKeywords);

    /// <summary>Compiles a procedural sky graph ("shaderType": "sky") into SkyGraph.wgsl.</summary>
    public static ShaderGraphCompileResult CompileSky(ShaderGraphData graph, string template, IReadOnlyCollection<string> activeKeywords = null) =>
        CompileOutput(graph, template, ShaderGraphData.SkyMasterType, "skyOut", "sky", activeKeywords);

    static ShaderGraphCompileResult CompileOutput(ShaderGraphData graph, string template, string masterType, string outVar, string kind, IReadOnlyCollection<string> activeKeywords)
    {
        var res = new ShaderGraphCompileResult();
        if (graph == null) { res.Errors.Add("No shader graph loaded."); return res; }
        if (string.IsNullOrEmpty(template)) { res.Errors.Add("Shader graph template is missing."); return res; }
        if (!template.Contains(CodeMarker)) { res.Errors.Add("Shader graph template is missing the " + CodeMarker + " marker."); return res; }
        var master = graph.Master;
        if (master == null || master.Type != masterType) { res.Errors.Add($"A {kind} graph must have a {masterType} node as node 0."); return res; }
        var seenIds = new HashSet<int>();
        foreach (var n in graph.Nodes)
        {
            if (!seenIds.Add(n.Id)) res.Errors.Add($"Duplicate node id #{n.Id}.");
            var def = ShaderGraphLibrary.GetDef(n.Type);
            if (def == null) { res.Errors.Add($"Node #{n.Id} has unknown type '{n.Type}'."); continue; }
            if (n.Type == "property" || n.Type == "sample_tex")
                res.Errors.Add($"Node #{n.Id} '{def.Title}' is not supported in a {kind} graph (no material bind group).");
            else if (n.Type == "keyword_bool" && !graph.Keywords.Contains(n.GetString("keyword")))
                res.Errors.Add($"Keyword node #{n.Id}: keyword '{n.GetString("keyword")}' is not declared in the graph's keywords list.");
            else if (n.Type == "custom_function" && string.IsNullOrWhiteSpace(n.GetString("code")))
                res.Errors.Add($"Custom Function node #{n.Id}: WGSL code is empty.");
            else if (n.Type != masterType && !s_OutputCommonNodes.Contains(n.Type)
                     && !(kind == "post" && (n.Type == "post_screen_uv" || n.Type == "post_scene_color" || n.Type == "post_scene_depth"))
                     && !(kind == "sky" && n.Type == "sky_direction"))
                res.Errors.Add($"Node #{n.Id} '{def.Title}' cannot be used in a {kind} graph.");
        }
        foreach (var e in graph.Edges)
        {
            var from = graph.FindNode(e.From); var to = graph.FindNode(e.To);
            if (from == null) { res.Errors.Add($"Connection references missing source node #{e.From}."); continue; }
            if (to == null) { res.Errors.Add($"Connection references missing target node #{e.To}."); continue; }
            var fdef = ShaderGraphLibrary.GetDef(from.Type); var tdef = ShaderGraphLibrary.GetDef(to.Type);
            if (fdef == null || tdef == null) continue;
            if (e.FromPort < 0 || e.FromPort >= fdef.Outputs.Length) res.Errors.Add($"Connection from node #{from.Id}: invalid output port {e.FromPort}.");
            if (e.ToPort < 0 || e.ToPort >= tdef.Inputs.Length) res.Errors.Add($"Connection to node #{to.Id}: invalid input port {e.ToPort}.");
        }
        if (res.Errors.Count > 0) return res;
        var gen = new Gen(graph, res, ShaderStages.Fragment, activeKeywords);
        string body = gen.RunOutput(master, ShaderPortType.Vec3, outVar);
        res.NodeCount = graph.Nodes.Count; res.EdgeCount = graph.Edges.Count; res.EmittedNodes = gen.EmittedCount;
        if (res.Errors.Count > 0) return res;
        string wgsl = template.Replace(CodeMarker, body);
        if (wgsl.Contains(ConstsMarker)) wgsl = wgsl.Replace(ConstsMarker, BuildKeywordConsts(graph, activeKeywords));
        if (wgsl.Contains(FunctionsMarker)) wgsl = wgsl.Replace(FunctionsMarker, string.Join("\n", gen.Helpers));
        res.Wgsl = wgsl;
        return res;
    }

    static ShaderGraphCompileResult CompileInternal(ShaderGraphData graph, string template, bool geometryOnly, IReadOnlyCollection<string> activeKeywords)
    {
        var res = new ShaderGraphCompileResult();
        if (graph == null) { res.Errors.Add("No shader graph loaded."); return res; }
        if (string.IsNullOrEmpty(template)) { res.Errors.Add("Shader graph template is missing."); return res; }
        if (!template.Contains(CodeMarker)) { res.Errors.Add("Shader graph template is missing the " + CodeMarker + " marker."); return res; }
        if (!template.Contains(VertexCodeMarker)) { res.Errors.Add("Shader graph template is missing the " + VertexCodeMarker + " marker."); return res; }
        var master = graph.Master;
        if (master == null) { res.Errors.Add("The graph has no Fragment Output node."); return res; }
        if (master.Type != ShaderGraphData.MasterType) { res.Errors.Add("Node 0 must be the Fragment Output."); return res; }
        var vmaster = graph.VertexMaster;
        if (graph.Nodes.Count(n => n.Type == ShaderGraphData.VertexMasterType) > 1) res.Errors.Add("The graph has more than one Vertex Output node.");
        if (vmaster != null && ShaderStages.Normalize(vmaster.Stage) != ShaderStages.Vertex) res.Errors.Add("The Vertex Output node must belong to the Vertex stage.");
        var lmaster = graph.LightMaster;
        if (graph.Nodes.Count(n => n.Type == ShaderGraphData.LightMasterType) > 1) res.Errors.Add("The graph has more than one Light Output node.");
        if (lmaster != null && ShaderStages.Normalize(lmaster.Stage) != ShaderStages.Light) res.Errors.Add("The Light Output node must belong to the Light stage.");
        if (ShaderStages.Normalize(master.Stage) != ShaderStages.Fragment) res.Errors.Add("Node 0 (Fragment Output) must belong to the Fragment stage.");
        foreach (var rm in graph.RenderModes)
            if (!ShaderRenderModes.IsKnown(rm)) res.Warnings.Add($"Unknown render_mode '{rm}' is ignored.");
        if (!geometryOnly && graph.HasCustomLight)
        {
            if (!template.Contains(LightBeginMarker) || !template.Contains(LightEndMarker))
                res.Errors.Add("Shader graph template is missing the custom light markers (" + LightBeginMarker + " / " + LightEndMarker + ").");
        }

        // ---- property limits (uniform slots / texture slots)
        int uniformCount = 0, textureCount = 0;
        foreach (var p in graph.Properties)
        {
            if (p.IsTexture) { textureCount++; if (textureCount > 3) res.Errors.Add($"Texture property '{p.Name}' exceeds the limit of 3 texture properties per graph."); }
            else { uniformCount++; if (uniformCount > 16) res.Errors.Add($"Property '{p.Name}' exceeds the limit of 16 properties per graph."); }
        }

        // ---- node / edge sanity
        var seenIds = new HashSet<int>();
        foreach (var n in graph.Nodes)
        {
            if (!seenIds.Add(n.Id)) res.Errors.Add($"Duplicate node id #{n.Id}.");
            var def = ShaderGraphLibrary.GetDef(n.Type);
            if (def == null) { res.Errors.Add($"Node #{n.Id} has unknown type '{n.Type}'."); continue; }
            string nstage = ShaderStages.Normalize(n.Stage);
            if (!ShaderGraphLibrary.AllowedInStage(def, nstage))
                res.Errors.Add($"Node #{n.Id} '{def.Title}' is not available in the {ShaderStages.Title(nstage)} stage.");
            if (n.Type == "property")
            {
                string pn = n.GetString("prop");
                var prop = graph.FindProperty(pn);
                if (prop == null) res.Errors.Add($"Property node #{n.Id}: property '{pn}' does not exist.");
                else if (prop.IsTexture) res.Errors.Add($"Property node #{n.Id}: '{pn}' is a Texture2D — use a Sample Texture 2D node instead.");
            }
            else if (n.Type == "sample_tex")
            {
                string tn = n.GetString("tex");
                var prop = graph.FindProperty(tn);
                if (prop == null) res.Errors.Add($"Sample Texture node #{n.Id}: texture property '{tn}' does not exist.");
                else if (!prop.IsTexture) res.Errors.Add($"Sample Texture node #{n.Id}: '{tn}' is not a Texture2D property.");
                else if (graph.TextureSlotOf(tn) < 0) res.Errors.Add($"Sample Texture node #{n.Id}: texture '{tn}' is beyond the 3 texture binding slots.");
            }
            else if (n.Type == "keyword_bool" && !graph.Keywords.Contains(n.GetString("keyword")))
                res.Errors.Add($"Keyword node #{n.Id}: keyword '{n.GetString("keyword")}' is not declared in the graph's keywords list.");
            else if (n.Type == "custom_function" && string.IsNullOrWhiteSpace(n.GetString("code")))
                res.Errors.Add($"Custom Function node #{n.Id}: WGSL code is empty.");
            else if (n.Type == "post_master" || n.Type == "sky_master" || n.Type == "post_screen_uv" || n.Type == "post_scene_color" || n.Type == "post_scene_depth" || n.Type == "sky_direction")
                res.Errors.Add($"Node #{n.Id} '{def.Title}' is only available in post / sky graphs.");
        }
        foreach (var e in graph.Edges)
        {
            var from = graph.FindNode(e.From); var to = graph.FindNode(e.To);
            if (from == null) { res.Errors.Add($"Connection references missing source node #{e.From}."); continue; }
            if (to == null) { res.Errors.Add($"Connection references missing target node #{e.To}."); continue; }
            var fdef = ShaderGraphLibrary.GetDef(from.Type); var tdef = ShaderGraphLibrary.GetDef(to.Type);
            if (fdef == null || tdef == null) continue;
            if (ShaderStages.Normalize(from.Stage) != ShaderStages.Normalize(to.Stage))
                res.Errors.Add($"Connection from node #{from.Id} ({ShaderStages.Title(from.Stage)}) to node #{to.Id} ({ShaderStages.Title(to.Stage)}) crosses shader stages — nodes can only connect within the same stage.");
            if (e.FromPort < 0 || e.FromPort >= fdef.Outputs.Length) res.Errors.Add($"Connection from node #{from.Id}: invalid output port {e.FromPort}.");
            if (e.ToPort < 0 || e.ToPort >= tdef.Inputs.Length) res.Errors.Add($"Connection to node #{to.Id}: invalid input port {e.ToPort}.");
        }
        if (res.Errors.Count > 0) return res;

        var fgen = new Gen(graph, res, ShaderStages.Fragment, activeKeywords);
        string fragCode = fgen.RunFragment(master);
        var vgen = new Gen(graph, res, ShaderStages.Vertex, activeKeywords);
        string vertCode = vgen.RunVertex(vmaster);
        string lightCode = null;
        Gen lgen = null;
        if (!geometryOnly && graph.HasCustomLight && lmaster != null)
        {
            lgen = new Gen(graph, res, ShaderStages.Light, activeKeywords);
            lightCode = lgen.RunLight(lmaster);
        }
        res.NodeCount = graph.Nodes.Count;
        res.EdgeCount = graph.Edges.Count;
        res.EmittedNodes = fgen.EmittedCount + vgen.EmittedCount + (lgen?.EmittedCount ?? 0);
        if (res.Errors.Count > 0) return res;
        string wgsl = template.Replace(CodeMarker, fragCode).Replace(VertexCodeMarker, vertCode);
        if (wgsl.Contains(FunctionsMarker))
        {
            var allHelpers = new List<string>();
            allHelpers.AddRange(fgen.Helpers); allHelpers.AddRange(vgen.Helpers);
            if (lgen != null) allHelpers.AddRange(lgen.Helpers);
            wgsl = wgsl.Replace(FunctionsMarker, string.Join("\n", allHelpers));
        }
        if (wgsl.Contains(ConstsMarker))
            wgsl = wgsl.Replace(ConstsMarker, geometryOnly ? BuildKeywordConsts(graph, activeKeywords) : BuildGraphConsts(graph, activeKeywords));
        if (!geometryOnly)
        {
            if (graph.HasCustomLight) wgsl = ApplyLightRegion(wgsl, lightCode ?? "");
            else wgsl = wgsl.Replace(LightBeginMarker, "").Replace(LightEndMarker, "");
        }
        res.Wgsl = wgsl;
        return res;
    }

    sealed class Gen
    {
        readonly ShaderGraphData _g;
        readonly ShaderGraphCompileResult _res;
        readonly string _stage;
        readonly Dictionary<(int, int), string> _expr = new();   // output port -> WGSL expression / variable name
        readonly Dictionary<(int, int), ShaderPortType> _type = new();
        readonly HashSet<int> _emitted = new();
        readonly HashSet<int> _visiting = new();
        readonly List<string> _lines = new();
        readonly List<string> _helpers = new();
        readonly IReadOnlyCollection<string> _activeKeywords;
        public List<string> Helpers => _helpers;
        public int EmittedCount => _emitted.Count;
        bool IsVertex => _stage == ShaderStages.Vertex;
        bool IsLight => _stage == ShaderStages.Light;

        public Gen(ShaderGraphData g, ShaderGraphCompileResult res, string stage, IReadOnlyCollection<string> activeKeywords = null)
        {
            _g = g; _res = res; _stage = ShaderStages.Normalize(stage); _activeKeywords = activeKeywords;
        }

        void Err(string message) { if (!_res.Errors.Contains(message)) _res.Errors.Add(message); }

        string DefaultFor(ShaderPortType t, ShaderNodeDef def, int port)
        {
            if (port < 0 || port >= def.Inputs.Length) return ShaderPortDef.DefaultLiteral(t);
            var pd = def.Inputs[port];
            if (pd.Type != ShaderPortType.Dynamic) return Coerce(pd.Default, pd.Type, t);
            // dynamic port defaults are authored as constants ("1.0" for Multiply B, "0.5" for Lerp T, ...)
            string d = pd.Default ?? "0.0";
            ShaderPortType dt = d.StartsWith("vec4f") ? ShaderPortType.Vec4 : d.StartsWith("vec3f") ? ShaderPortType.Vec3 : d.StartsWith("vec2f") ? ShaderPortType.Vec2 : ShaderPortType.Float;
            return Coerce(d, dt, t);
        }

        string InputExpr(ShaderNode node, ShaderNodeDef def, int port, ShaderPortType want)
        {
            var edge = _g.InputEdge(node.Id, port);
            if (edge == null) return DefaultFor(want, def, port);
            var src = _g.FindNode(edge.From);
            if (src == null) { Err($"Node #{node.Id}: connection from missing node #{edge.From}."); return DefaultFor(want, def, port); }
            var sdef = ShaderGraphLibrary.GetDef(src.Type);
            if (sdef == null || edge.FromPort < 0 || edge.FromPort >= sdef.Outputs.Length) { Err($"Node #{node.Id}: invalid connection from node #{src.Id} port {edge.FromPort}."); return DefaultFor(want, def, port); }
            Emit(src);
            if (!_expr.TryGetValue((src.Id, edge.FromPort), out var expr)) return DefaultFor(want, def, port);
            var st = _type.TryGetValue((src.Id, edge.FromPort), out var t) ? t : ShaderGraphLibrary.OutputType(_g, src, edge.FromPort);
            return Coerce(expr, st, want);
        }

        void SetOut(int nodeId, int port, ShaderPortType type, string expr, bool declare, string varName = null)
        {
            string name = varName ?? $"n{nodeId}_{port}";
            _type[(nodeId, port)] = type;
            if (declare) { _lines.Add($"let {name}: {WgslType(type)} = {expr};"); _expr[(nodeId, port)] = name; }
            else _expr[(nodeId, port)] = expr;
        }

        void Emit(ShaderNode node)
        {
            if (_emitted.Contains(node.Id)) return;
            if (_visiting.Contains(node.Id)) { Err($"Cycle detected in the shader graph at node #{node.Id}."); return; }
            var def = ShaderGraphLibrary.GetDef(node.Type);
            if (def == null) { Err($"Node #{node.Id} has unknown type '{node.Type}'."); return; }
            if (ShaderGraphData.MasterType == node.Type) { Err("The Fragment Output cannot be used as a value source."); return; }
            if (ShaderGraphData.VertexMasterType == node.Type) { Err("The Vertex Output cannot be used as a value source."); return; }
            if (ShaderGraphData.LightMasterType == node.Type) { Err("The Light Output cannot be used as a value source."); return; }
            if (ShaderStages.Normalize(node.Stage) != _stage) { Err($"Node #{node.Id} belongs to the {ShaderStages.Title(node.Stage)} stage and cannot be evaluated in the {ShaderStages.Title(_stage)} stage."); return; }
            _visiting.Add(node.Id);
            try
            {
                switch (node.Type)
                {
                    // ---- stage inputs (aliases to template variables)
                    case "uv": SetOut(node.Id, 0, ShaderPortType.Vec2, "uv", false); break;
                    case "time": SetOut(node.Id, 0, ShaderPortType.Float, "graph_time()", false); break;
                    case "world_position": SetOut(node.Id, 0, ShaderPortType.Vec3, "i.worldPos", false); break;
                    case "world_normal": SetOut(node.Id, 0, ShaderPortType.Vec3, "geoN", false); break;
                    case "view_direction": SetOut(node.Id, 0, ShaderPortType.Vec3, "V", false); break;
                    case "tint": SetOut(node.Id, 0, ShaderPortType.Vec4, "obj.tint", false); break;
                    case "vertex_position": SetOut(node.Id, 0, ShaderPortType.Vec3, "v.position", false); break;
                    case "vertex_normal": SetOut(node.Id, 0, ShaderPortType.Vec3, "v.normal", false); break;
                    case "vertex_uv": SetOut(node.Id, 0, ShaderPortType.Vec2, "v.uv", false); break;

                    // ---- light stage inputs (aliases to the per-light variables in the cluster loop)
                    case "light_color": SetOut(node.Id, 0, ShaderPortType.Vec3, "lcColor", false); break;
                    case "light_attenuation": SetOut(node.Id, 0, ShaderPortType.Float, "lcAtten", false); break;
                    case "light_radiance": SetOut(node.Id, 0, ShaderPortType.Vec3, "lcRadiance", false); break;
                    case "light_direction": SetOut(node.Id, 0, ShaderPortType.Vec3, "L", false); break;
                    case "light_is_directional": SetOut(node.Id, 0, ShaderPortType.Float, "select(0.0, 1.0, ltype < 0.5)", false); break;
                    case "surface_albedo": SetOut(node.Id, 0, ShaderPortType.Vec3, "albedo", false); break;
                    case "surface_diffuse": SetOut(node.Id, 0, ShaderPortType.Vec3, "diffColor", false); break;
                    case "surface_f0": SetOut(node.Id, 0, ShaderPortType.Vec3, "F0", false); break;
                    case "surface_normal": SetOut(node.Id, 0, ShaderPortType.Vec3, "N", false); break;
                    case "surface_metallic": SetOut(node.Id, 0, ShaderPortType.Float, "metallic", false); break;
                    case "surface_roughness": SetOut(node.Id, 0, ShaderPortType.Float, "roughness", false); break;
                    case "surface_ao": SetOut(node.Id, 0, ShaderPortType.Float, "ao", false); break;
                    case "surface_alpha": SetOut(node.Id, 0, ShaderPortType.Float, "alpha", false); break;
                    case "surface_emission": SetOut(node.Id, 0, ShaderPortType.Vec3, "s.emission", false); break;

                    // ---- R6: post / sky graph inputs, keywords, custom function
                    case "post_screen_uv": SetOut(node.Id, 0, ShaderPortType.Vec2, "uv", false); break;
                    case "post_scene_color": SetOut(node.Id, 0, ShaderPortType.Vec3, "sceneCol", false); break;
                    case "post_scene_depth": SetOut(node.Id, 0, ShaderPortType.Float, "sceneDepth", false); break;
                    case "sky_direction": SetOut(node.Id, 0, ShaderPortType.Vec3, "skyDir", false); break;
                    case "keyword_bool":
                        {
                            string kw = node.GetString("keyword");
                            if (!_g.Keywords.Contains(kw)) { Err($"Keyword node #{node.Id}: keyword '{kw}' is not declared."); break; }
                            bool on = _activeKeywords != null && _activeKeywords.Contains(kw);
                            SetOut(node.Id, 0, ShaderPortType.Float, on ? "1.0" : "0.0", true);
                            break;
                        }
                    case "custom_function":
                        {
                            string code = node.GetString("code");
                            if (string.IsNullOrWhiteSpace(code)) { Err($"Custom Function node #{node.Id}: code is empty."); break; }
                            string a = InputExpr(node, def, 0, ShaderPortType.Vec4);
                            string b = InputExpr(node, def, 1, ShaderPortType.Vec4);
                            string c = InputExpr(node, def, 2, ShaderPortType.Vec4);
                            string fn = $"sg_custom_{node.Id}";
                            _helpers.Add($"fn {fn}(a: vec4f, b: vec4f, c: vec4f) -> vec4f {{\n{code}\n}}");
                            SetOut(node.Id, 0, ShaderPortType.Vec4, $"{fn}({a}, {b}, {c})", true);
                            break;
                        }

                    // ---- property read
                    case "property":
                        {
                            var prop = _g.FindProperty(node.GetString("prop"));
                            if (prop == null || prop.IsTexture) { Err($"Property node #{node.Id} has no valid property."); break; }
                            int slot = _g.UniformSlotOf(prop.Name);
                            if (slot < 0) { Err($"Property node #{node.Id}: '{prop.Name}' has no uniform slot."); break; }
                            string expr = prop.Type switch
                            {
                                "Color" => $"mat.custom[{slot}]",
                                "Vector2" => $"mat.custom[{slot}].xy",
                                _ => $"mat.custom[{slot}].x",
                            };
                            SetOut(node.Id, 0, prop.PortType, expr, true);
                            break;
                        }

                    // ---- constants
                    case "const_float": SetOut(node.Id, 0, ShaderPortType.Float, Lit(node.GetFloat("value", 0f)), true); break;
                    case "const_vec2": SetOut(node.Id, 0, ShaderPortType.Vec2, $"vec2f({Lit(node.GetFloat("x"))}, {Lit(node.GetFloat("y"))})", true); break;
                    case "const_vec3": SetOut(node.Id, 0, ShaderPortType.Vec3, $"vec3f({Lit(node.GetFloat("x"))}, {Lit(node.GetFloat("y"))}, {Lit(node.GetFloat("z"))})", true); break;
                    case "const_color":
                        {
                            // colour constants are authored in sRGB in the editor -> linear values in the shader (matches material colour properties)
                            float r = MathF.Pow(MathF.Max(0f, node.GetFloat("r", 1f)), 2.2f);
                            float g = MathF.Pow(MathF.Max(0f, node.GetFloat("g", 1f)), 2.2f);
                            float b = MathF.Pow(MathF.Max(0f, node.GetFloat("b", 1f)), 2.2f);
                            float a = node.GetFloat("a", 1f);
                            SetOut(node.Id, 0, ShaderPortType.Vec4, $"vec4f({Lit(r)}, {Lit(g)}, {Lit(b)}, {Lit(a)})", true);
                            break;
                        }

                    // ---- texture sampling
                    case "sample_tex":
                        {
                            string tn = node.GetString("tex");
                            int slot = _g.TextureSlotOf(tn);
                            if (slot < 0) { Err($"Sample Texture node #{node.Id}: no texture property selected."); break; }
                            string uv = InputExpr(node, def, 0, ShaderPortType.Vec2);
                            string sname = $"s{node.Id}";
                            // textureSample needs implicit derivatives in uniform control flow: the vertex stage samples LOD 0, the
                            // per-light stage runs inside the (non-uniform) cluster loop and uses gradients taken once in fs_main.
                            string sampleCall = IsVertex ? $"textureSampleLevel(tex{slot}, matSampler, {uv}, 0.0)"
                                : IsLight ? $"textureSampleGrad(tex{slot}, matSampler, {uv}, lightUvDx, lightUvDy)"
                                : $"textureSample(tex{slot}, matSampler, {uv})";
                            _lines.Add($"let {sname} = {sampleCall};");
                            SetOut(node.Id, 0, ShaderPortType.Vec4, sname, false);
                            SetOut(node.Id, 1, ShaderPortType.Float, $"{sname}.r", false);
                            SetOut(node.Id, 2, ShaderPortType.Float, $"{sname}.g", false);
                            SetOut(node.Id, 3, ShaderPortType.Float, $"{sname}.b", false);
                            SetOut(node.Id, 4, ShaderPortType.Float, $"{sname}.a", false);
                            break;
                        }

                    // ---- binary math (dynamic)
                    case "add": case "subtract": case "multiply": case "divide": case "power": case "minimum": case "maximum":
                        {
                            var ot = ShaderGraphLibrary.OutputType(_g, node, 0);
                            string a = InputExpr(node, def, 0, ot);
                            string b = InputExpr(node, def, 1, ot);
                            string expr = node.Type switch
                            {
                                "add" => $"({a} + {b})",
                                "subtract" => $"({a} - {b})",
                                "multiply" => $"({a} * {b})",
                                "divide" => $"({a} / {b})",
                                "power" => $"pow(abs({a}), {b})",
                                "minimum" => $"min({a}, {b})",
                                _ => $"max({a}, {b})",
                            };
                            SetOut(node.Id, 0, ot, expr, true);
                            break;
                        }
                    case "lerp":
                        {
                            var ot = ShaderGraphLibrary.OutputType(_g, node, 0);
                            string a = InputExpr(node, def, 0, ot);
                            string b = InputExpr(node, def, 1, ot);
                            string t = InputExpr(node, def, 2, ot);
                            SetOut(node.Id, 0, ot, $"mix({a}, {b}, {t})", true);
                            break;
                        }

                    // ---- unary math (dynamic)
                    case "saturate": case "oneminus": case "negate": case "abs": case "sin": case "cos": case "fract": case "floor":
                        {
                            var ot = ShaderGraphLibrary.OutputType(_g, node, 0);
                            string a = InputExpr(node, def, 0, ot);
                            string expr = node.Type switch
                            {
                                "saturate" => $"saturate({a})",
                                "oneminus" => $"({OneOf(ot)} - {a})",
                                "negate" => $"(-{a})",
                                "abs" => $"abs({a})",
                                "sin" => $"sin({a})",
                                "cos" => $"cos({a})",
                                "fract" => $"fract({a})",
                                _ => $"floor({a})",
                            };
                            SetOut(node.Id, 0, ot, expr, true);
                            break;
                        }

                    // ---- vector nodes
                    case "normalize":
                        {
                            string a = InputExpr(node, def, 0, ShaderPortType.Vec3);
                            SetOut(node.Id, 0, ShaderPortType.Vec3, $"normalize({a})", true);
                            break;
                        }
                    case "dot":
                        {
                            string a = InputExpr(node, def, 0, ShaderPortType.Vec3);
                            string b = InputExpr(node, def, 1, ShaderPortType.Vec3);
                            SetOut(node.Id, 0, ShaderPortType.Float, $"dot({a}, {b})", true);
                            break;
                        }
                    case "length":
                        {
                            string a = InputExpr(node, def, 0, ShaderPortType.Vec3);
                            SetOut(node.Id, 0, ShaderPortType.Float, $"length({a})", true);
                            break;
                        }
                    case "split":
                        {
                            string v = InputExpr(node, def, 0, ShaderPortType.Vec4);
                            string sname = $"s{node.Id}";
                            _lines.Add($"let {sname} = {v};");
                            SetOut(node.Id, 0, ShaderPortType.Float, $"{sname}.x", false);
                            SetOut(node.Id, 1, ShaderPortType.Float, $"{sname}.y", false);
                            SetOut(node.Id, 2, ShaderPortType.Float, $"{sname}.z", false);
                            SetOut(node.Id, 3, ShaderPortType.Float, $"{sname}.w", false);
                            break;
                        }
                    case "combine":
                        {
                            string r = InputExpr(node, def, 0, ShaderPortType.Float);
                            string g = InputExpr(node, def, 1, ShaderPortType.Float);
                            string b = InputExpr(node, def, 2, ShaderPortType.Float);
                            string a = InputExpr(node, def, 3, ShaderPortType.Float);
                            SetOut(node.Id, 0, ShaderPortType.Vec4, $"vec4f({r}, {g}, {b}, {a})", true);
                            break;
                        }
                    case "fresnel":
                        {
                            string n = InputExpr(node, def, 0, ShaderPortType.Vec3);
                            string v = InputExpr(node, def, 1, ShaderPortType.Vec3);
                            string p = InputExpr(node, def, 2, ShaderPortType.Float);
                            SetOut(node.Id, 0, ShaderPortType.Float, $"pow(1.0 - saturate(dot(normalize({n}), normalize({v}))), max({p}, 0.001))", true);
                            break;
                        }
                    default:
                        Err($"Node #{node.Id}: code generation is not implemented for '{node.Type}'.");
                        break;
                }
                _emitted.Add(node.Id);
            }
            finally { _visiting.Remove(node.Id); }
        }

        /// <summary>Generates a single-output stage body (post / sky graphs): evaluates the master node's Color input into a local variable.</summary>
        public string RunOutput(ShaderNode master, ShaderPortType outType, string outVar)
        {
            var def = ShaderGraphLibrary.GetDef(master.Type);
            string expr = InputExpr(master, def, 0, outType);
            var sb = new StringBuilder();
            foreach (var line in _lines) sb.Append("  ").Append(line).Append('\n');
            sb.Append($"  let {outVar}: {WgslType(outType)} = {expr};\n");
            return sb.ToString();
        }

        /// <summary>Generates the fragment stage body (assigns every GraphSurface field; unconnected inputs use their defaults).</summary>
        public string RunFragment(ShaderNode master)
        {
            var def = ShaderGraphLibrary.GetDef(master.Type);
            var sb = new StringBuilder();
            string baseColor = InputExpr(master, def, 0, ShaderPortType.Vec3);
            string alpha = InputExpr(master, def, 1, ShaderPortType.Float);
            string metallic = InputExpr(master, def, 2, ShaderPortType.Float);
            string smoothness = InputExpr(master, def, 3, ShaderPortType.Float);
            bool normalConnected = _g.HasInputEdge(master.Id, 4);
            string normalTs = normalConnected ? InputExpr(master, def, 4, ShaderPortType.Vec3) : "vec3f(0.0, 0.0, 1.0)";
            string emission = InputExpr(master, def, 5, ShaderPortType.Vec3);
            string ao = InputExpr(master, def, 6, ShaderPortType.Float);

            foreach (var line in _lines) sb.Append("  ").Append(line).Append('\n');
            sb.Append("  s.baseColor = vec4f(").Append(baseColor).Append(", ").Append(alpha).Append(");\n");
            sb.Append("  s.metallic = ").Append(metallic).Append(";\n");
            sb.Append("  s.roughness = 1.0 - (").Append(smoothness).Append(");\n");
            sb.Append("  s.ao = ").Append(ao).Append(";\n");
            sb.Append("  s.emission = ").Append(emission).Append(";\n");
            sb.Append("  s.normalTS = ").Append(normalTs).Append(";\n");
            sb.Append("  s.useNormal = ").Append(normalConnected ? "1.0" : "0.0").Append(";\n");
            return sb.ToString();
        }

        /// <summary>Generates the per-light stage body (Godot light()-style function): executes inside the cluster light loop
        /// instead of the built-in PBR BRDF. Unconnected outputs fall back to the built-in Cook-Torrance terms.</summary>
        public string RunLight(ShaderNode lmaster)
        {
            var def = ShaderGraphLibrary.GetDef(lmaster.Type);
            string diffuse = InputExpr(lmaster, def, 0, ShaderPortType.Vec3);
            string specular = InputExpr(lmaster, def, 1, ShaderPortType.Vec3);
            var sb = new StringBuilder();
            sb.Append("    let lcRadiance = lcColor * lcAtten;\n");
            sb.Append("    let lcNdotL = max(dot(N, L), 0.0);\n");
            sb.Append("    let lcHv = V + L;\n");
            sb.Append("    let lcH = lcHv * inverseSqrt(max(dot(lcHv, lcHv), 1e-12));\n");
            sb.Append("    let lcNdotH = max(dot(N, lcH), 0.0);\n");
            sb.Append("    let lcHdotV = max(dot(lcH, V), 0.0);\n");
            sb.Append("    let lcD = distributionGGX(lcNdotH, roughness);\n");
            sb.Append("    let lcG = geometrySchlickGGX(NdotV, roughness) * geometrySchlickGGX(lcNdotL, roughness);\n");
            sb.Append("    let lcF = fresnelSchlick(lcHdotV, F0);\n");
            sb.Append("    let lcSpec = (lcD * lcG * lcF) / (4.0 * NdotV * lcNdotL + 1e-4);\n");
            sb.Append("    let lcKd = vec3f(1.0) - lcF;\n");
            sb.Append("    let lcDefaultDiffuse = lcKd * diffColor / PI * lcNdotL;\n");
            sb.Append("    let lcDefaultSpecular = lcSpec * lcNdotL;\n");
            foreach (var line in _lines) sb.Append("    ").Append(line).Append('\n');
            sb.Append("    let lcDiffuseOut: vec3f = ").Append(diffuse).Append(";\n");
            sb.Append("    let lcSpecularOut: vec3f = ").Append(specular).Append(";\n");
            sb.Append("    color += (lcDiffuseOut + lcSpecularOut) * lcRadiance;\n");
            return sb.ToString();
        }

        /// <summary>Generates the vertex stage body (object-space Position / Normal and mesh UV; unconnected inputs pass through).</summary>
        public string RunVertex(ShaderNode vmaster)
        {
            var sb = new StringBuilder();
            string pos = "v.position", nrm = "v.normal", uvv = "v.uv";
            if (vmaster != null)
            {
                var def = ShaderGraphLibrary.GetDef(vmaster.Type);
                pos = InputExpr(vmaster, def, 0, ShaderPortType.Vec3);
                nrm = InputExpr(vmaster, def, 1, ShaderPortType.Vec3);
                uvv = InputExpr(vmaster, def, 2, ShaderPortType.Vec2);
            }
            foreach (var line in _lines) sb.Append("  ").Append(line).Append('\n');
            sb.Append("  s.position = ").Append(pos).Append(";\n");
            sb.Append("  s.normal = ").Append(nrm).Append(";\n");
            sb.Append("  s.uv = ").Append(uvv).Append(";\n");
            return sb.ToString();
        }
    }
}
