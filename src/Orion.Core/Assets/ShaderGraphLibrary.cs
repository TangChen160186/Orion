namespace Orion;

public sealed class ShaderPortDef
{
    public string Name;
    public ShaderPortType Type;
    /// <summary>WGSL expression used when the input port is unconnected (constants, or stage variables such as geoN / V / uv).</summary>
    public string Default;

    public ShaderPortDef(string name, ShaderPortType type, string def = null)
    {
        Name = name; Type = type;
        Default = def ?? DefaultLiteral(type);
    }

    public static string DefaultLiteral(ShaderPortType t) => t switch
    {
        ShaderPortType.Vec2 => "vec2f(0.0)",
        ShaderPortType.Vec3 => "vec3f(0.0)",
        ShaderPortType.Vec4 => "vec4f(0.0)",
        _ => "0.0",
    };
}

public sealed class ShaderNodeDef
{
    public string Type = "";
    public string Title = "";
    public string Category = "";
    public string Description = "";
    public ShaderPortDef[] Inputs = Array.Empty<ShaderPortDef>();
    public ShaderPortDef[] Outputs = Array.Empty<ShaderPortDef>();
    /// <summary>Stage availability (Godot VisualShader-style functions): most value nodes work in every stage; inputs and
    /// output nodes are stage specific.</summary>
    public bool AllowVertex = true, AllowFragment = true, AllowLight = false;
    public bool IsMaster => Category == "Master";
}

/// <summary>
/// Library of shader graph node types (metadata shared by the compiler and the graph editor) plus the
/// default graph templates (empty PBR graph and the animated "Rim Glow" showcase graph).
/// </summary>
public static class ShaderGraphLibrary
{
    public static readonly string[] MenuCategories = { "Input", "Light", "Property", "Constant", "Math", "Vector", "Texture" };

    static readonly Dictionary<string, ShaderNodeDef> s_Defs = BuildDefs();
    static readonly Dictionary<string, List<ShaderNodeDef>> s_Menu = new();

    public static ShaderNodeDef GetDef(string type) => type != null && s_Defs.TryGetValue(type, out var d) ? d : null;
    public static bool Exists(string type) => type != null && s_Defs.ContainsKey(type);
    public static IEnumerable<ShaderNodeDef> AllDefs => s_Defs.Values;
    public static bool AllowedInStage(ShaderNodeDef def, string stage)
    {
        if (def == null) return false;
        stage = ShaderStages.Normalize(stage);
        return stage == ShaderStages.Vertex ? def.AllowVertex : stage == ShaderStages.Light ? def.AllowLight : def.AllowFragment;
    }

    static List<ShaderNodeDef> MenuList(string stage)
    {
        stage = ShaderStages.Normalize(stage);
        if (!s_Menu.TryGetValue(stage, out var list))
        {
            list = new List<ShaderNodeDef>();
            foreach (var cat in MenuCategories)
                foreach (var d in s_Defs.Values)
                    if (d.Category == cat && !d.IsMaster && AllowedInStage(d, stage)) list.Add(d);
            s_Menu[stage] = list;
        }
        return list;
    }

    /// <summary>Node types that can be added from the "Add Node" menu in the given stage (everything except output nodes).</summary>
    public static IReadOnlyList<ShaderNodeDef> MenuDefsFor(string stage) => MenuList(stage);
    public static IReadOnlyList<ShaderNodeDef> MenuDefs => MenuDefsFor(ShaderStages.Fragment);

    static ShaderPortDef P(string name, ShaderPortType t, string def = null) => new(name, t, def);

    static Dictionary<string, ShaderNodeDef> BuildDefs()
    {
        var d = new Dictionary<string, ShaderNodeDef>();
        void Add(ShaderNodeDef def) => d[def.Type] = def;
        ShaderNodeDef N(string type, string title, string cat, ShaderPortDef[] ins, ShaderPortDef[] outs, string desc = "") =>
            new() { Type = type, Title = title, Category = cat, Inputs = ins ?? Array.Empty<ShaderPortDef>(), Outputs = outs ?? Array.Empty<ShaderPortDef>(), Description = desc };
        var D = ShaderPortType.Dynamic;
        var F = ShaderPortType.Float; var V2 = ShaderPortType.Vec2; var V3 = ShaderPortType.Vec3; var V4 = ShaderPortType.Vec4;

        // ---- stage outputs
        // Fragment Output (type "master", always node 0): every input is optional — unconnected ports fall back to their default values.
        Add(N(ShaderGraphData.MasterType, "Fragment Output", "Master",
            new[] { P("Base Color", V3, "vec3f(0.8, 0.8, 0.8)"), P("Alpha", F, "1.0"), P("Metallic", F, "0.0"), P("Smoothness", F, "0.5"),
                    P("Normal (TS)", V3, "vec3f(0.0, 0.0, 1.0)"), P("Emission", V3, "vec3f(0.0)"), P("Ambient Occlusion", F, "1.0") },
            null, "Final fragment stage outputs. Every input is optional: unconnected ports keep the built-in defaults (Base Color 0.8 grey, Alpha 1.0, Metallic 0.0, Smoothness 0.5, Normal (0,0,1), Emission black, AO 1.0)."));
        Add(N(ShaderGraphData.VertexMasterType, "Vertex Output", "Master",
            new[] { P("Position", V3, "v.position"), P("Normal", V3, "v.normal"), P("UV", V2, "v.uv") },
            null, "Final vertex stage outputs. Every input is optional: unconnected ports pass the mesh vertex Position / Normal / UV through unchanged."));
        // Light Output (type "light_master"): Godot light()-style per-light function. Evaluated once per clustered light when any
        // input is connected; unconnected outputs keep the built-in Cook-Torrance result, so an empty Light stage = built-in PBR.
        Add(N(ShaderGraphData.LightMasterType, "Light Output", "Master",
            new[] { P("Diffuse", V3, "lcDefaultDiffuse"), P("Specular", V3, "lcDefaultSpecular") },
            null, "Per-light lighting output. (Diffuse + Specular) is multiplied by the incoming light radiance (colour × intensity × attenuation × shadow). Unconnected ports use the built-in PBR diffuse / specular terms, so leaving the Light stage empty keeps the standard shading."));

        // ---- light stage inputs (per-light custom lighting, Godot light() built-ins)
        Add(N("light_color", "Light Color", "Light", null, new[] { P("Color", V3, "lcColor") }, "Incoming light colour × intensity (before attenuation and shadow)."));
        Add(N("light_attenuation", "Light Attenuation", "Light", null, new[] { P("Attenuation", F, "lcAtten") }, "Distance / spot falloff × shadow factor (1 = unattenuated)."));
        Add(N("light_radiance", "Light Radiance", "Light", null, new[] { P("Radiance", V3, "lcRadiance") }, "Light Color × Light Attenuation."));
        Add(N("light_direction", "Light Direction", "Light", null, new[] { P("Direction", V3, "L") }, "Normalized vector from the surface towards the light."));
        Add(N("light_is_directional", "Is Directional Light", "Light", null, new[] { P("Flag", F, "select(0.0, 1.0, ltype < 0.5)") }, "1.0 for directional lights, 0.0 for point / spot lights."));
        Add(N("surface_albedo", "Surface Albedo", "Light", null, new[] { P("Albedo", V3, "albedo") }, "Base Color × object tint (linear)."));
        Add(N("surface_diffuse", "Surface Diffuse", "Light", null, new[] { P("Diffuse", V3, "diffColor") }, "Albedo × (1 − Metallic)."));
        Add(N("surface_f0", "Surface F0", "Light", null, new[] { P("F0", V3, "F0") }, "Fresnel reflectance at normal incidence."));
        Add(N("surface_normal", "Surface Normal", "Light", null, new[] { P("Normal", V3, "N") }, "World-space shading normal (after normal mapping)."));
        Add(N("surface_metallic", "Surface Metallic", "Light", null, new[] { P("Metallic", F, "metallic") }));
        Add(N("surface_roughness", "Surface Roughness", "Light", null, new[] { P("Roughness", F, "roughness") }));
        Add(N("surface_ao", "Surface AO", "Light", null, new[] { P("AO", F, "ao") }));
        Add(N("surface_alpha", "Surface Alpha", "Light", null, new[] { P("Alpha", F, "alpha") }));
        Add(N("surface_emission", "Surface Emission", "Light", null, new[] { P("Emission", V3, "s.emission") }));

        // ---- scene inputs (fragment stage)
        Add(N("uv", "UV", "Input", null, new[] { P("UV", V2, "uv") }, "UV0 after the material's Tiling / Offset."));
        // ---- mesh inputs (vertex stage)
        Add(N("vertex_position", "Vertex Position", "Input", null, new[] { P("Position", V3, "v.position") }, "Object-space position of the mesh vertex."));
        Add(N("vertex_normal", "Vertex Normal", "Input", null, new[] { P("Normal", V3, "v.normal") }, "Object-space normal of the mesh vertex."));
        Add(N("vertex_uv", "Vertex UV", "Input", null, new[] { P("UV", V2, "v.uv") }, "Raw mesh UV (before the material's Tiling / Offset)."));
        Add(N("time", "Time", "Input", null, new[] { P("Time", F, "frame.misc.x") }, "Seconds since startup (animations)."));
        Add(N("world_position", "World Position", "Input", null, new[] { P("Position", V3, "i.worldPos") }));
        Add(N("world_normal", "World Normal", "Input", null, new[] { P("Normal", V3, "geoN") }, "Front-facing world-space normal."));
        Add(N("view_direction", "View Direction", "Input", null, new[] { P("View Dir", V3, "V") }, "Normalized vector from the surface to the camera."));
        Add(N("tint", "Object Tint", "Input", null, new[] { P("Tint", V4, "obj.tint") }, "Per-object Mesh Renderer Tint."));
        Add(N("fresnel", "Fresnel", "Input", new[] { P("Normal", V3, "geoN"), P("View Dir", V3, "V"), P("Power", F, "3.0") },
            new[] { P("Fresnel", F) }, "Rim factor: pow(1 - saturate(dot(N, V)), Power)."));

        // ---- exposed property
        Add(N("property", "Property", "Property", null, new[] { P("Out", D) }, "Reads an exposed property from the material."));

        // ---- constants
        Add(N("const_float", "Float", "Constant", null, new[] { P("Value", F) }));
        Add(N("const_vec2", "Vector 2", "Constant", null, new[] { P("Value", V2) }));
        Add(N("const_vec3", "Vector 3", "Constant", null, new[] { P("Value", V3) }));
        Add(N("const_color", "Color", "Constant", null, new[] { P("Value", V4) }, "sRGB colour constant."));

        // ---- texture
        Add(N("sample_tex", "Sample Texture 2D", "Texture", new[] { P("UV", V2, "uv") },
            new[] { P("RGBA", V4), P("R", F), P("G", F), P("B", F), P("A", F) }, "Samples a Texture2D property with the material sampler."));

        // ---- math (dynamic vector ports: Float / Vec2 / Vec3 / Vec4 promote automatically)
        Add(N("add", "Add", "Math", new[] { P("A", D, "0.0"), P("B", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("subtract", "Subtract", "Math", new[] { P("A", D, "0.0"), P("B", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("multiply", "Multiply", "Math", new[] { P("A", D, "1.0"), P("B", D, "1.0") }, new[] { P("Out", D) }));
        Add(N("divide", "Divide", "Math", new[] { P("A", D, "1.0"), P("B", D, "1.0") }, new[] { P("Out", D) }));
        Add(N("power", "Power", "Math", new[] { P("A", D, "1.0"), P("B", D, "2.0") }, new[] { P("Out", D) }));
        Add(N("minimum", "Minimum", "Math", new[] { P("A", D, "0.0"), P("B", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("maximum", "Maximum", "Math", new[] { P("A", D, "0.0"), P("B", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("lerp", "Lerp", "Math", new[] { P("A", D, "0.0"), P("B", D, "1.0"), P("T", D, "0.5") }, new[] { P("Out", D) }));
        Add(N("saturate", "Saturate", "Math", new[] { P("In", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("oneminus", "One Minus", "Math", new[] { P("In", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("negate", "Negate", "Math", new[] { P("In", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("abs", "Absolute", "Math", new[] { P("In", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("sin", "Sine", "Math", new[] { P("In", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("cos", "Cosine", "Math", new[] { P("In", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("fract", "Fraction", "Math", new[] { P("In", D, "0.0") }, new[] { P("Out", D) }));
        Add(N("floor", "Floor", "Math", new[] { P("In", D, "0.0") }, new[] { P("Out", D) }));

        // ---- vector
        Add(N("normalize", "Normalize", "Vector", new[] { P("In", V3, "vec3f(0.0)") }, new[] { P("Out", V3) }));
        Add(N("dot", "Dot Product", "Vector", new[] { P("A", V3, "vec3f(0.0)"), P("B", V3, "vec3f(0.0)") }, new[] { P("Out", F) }));
        Add(N("length", "Length", "Vector", new[] { P("In", V3, "vec3f(0.0)") }, new[] { P("Out", F) }));
        Add(N("split", "Split", "Vector", new[] { P("In", V4, "vec4f(0.0, 0.0, 0.0, 1.0)") },
            new[] { P("R", F), P("G", F), P("B", F), P("A", F) }, "Splits RGBA into four floats."));
        Add(N("combine", "Combine", "Vector", new[] { P("R", F, "0.0"), P("G", F, "0.0"), P("B", F, "0.0"), P("A", F, "1.0") },
            new[] { P("RGBA", V4) }, "Combines R, G, B and A into a colour / vector 4."));

        // ---- R6: post / sky graph outputs & inputs, keywords, custom function
        Add(N(ShaderGraphData.PostMasterType, "Post Output", "Master",
            new[] { P("Color", V3, "sceneCol") }, null,
            "Full-screen post-process output color (linear HDR before tonemapping). Unconnected = pass the scene color through."));
        Add(N(ShaderGraphData.SkyMasterType, "Sky Output", "Master",
            new[] { P("Color", V3, "skyColor(skyDir, frame.sunDir, frame.sunColor)") }, null,
            "Procedural sky radiance for a view direction (HDR). Unconnected = the built-in atmosphere gradient + sun disc."));
        Add(N("post_screen_uv", "Screen UV", "Post", null, new[] { P("UV", V2, "uv") }, "Full-screen UV (0..1, origin top-left)."));
        Add(N("post_scene_color", "Scene Color", "Post", null, new[] { P("Color", V3, "sceneCol") }, "HDR scene color after TAA / SSR / auto exposure, before bloom & tonemapping."));
        Add(N("post_scene_depth", "Scene Depth", "Post", null, new[] { P("Depth", F, "sceneDepth") }, "Linear view-space depth of the opaque scene at this pixel (in world units)."));
        Add(N("sky_direction", "Sky Direction", "Sky", null, new[] { P("Direction", V3, "skyDir") }, "Normalized world-space view direction for this sky pixel."));
        Add(N("keyword_bool", "Keyword", "Input", null, new[] { P("Enabled", F, "0.0") },
            "Returns 1.0 when the graph keyword named in the node's 'keyword' parameter is enabled on the material, otherwise 0.0 (compile-time constant)."));
        Add(N("custom_function", "Custom Function", "Math", new[] { P("A", V4, "vec4f(0.0)"), P("B", V4, "vec4f(0.0)"), P("C", V4, "vec4f(0.0)") },
            new[] { P("Result", V4) }, "Inline WGSL function body using inputs a, b, c (vec4f) that returns a vec4f (subgraph / custom function node)."));

        // ---- stage availability
        foreach (var t in new[] { ShaderGraphData.MasterType, "uv", "world_position", "world_normal", "view_direction", "tint", "fresnel",
                      ShaderGraphData.PostMasterType, ShaderGraphData.SkyMasterType, "post_screen_uv", "post_scene_color", "post_scene_depth", "sky_direction" })
            if (d.TryGetValue(t, out var fd)) fd.AllowVertex = false;
        foreach (var t in new[] { ShaderGraphData.VertexMasterType, "vertex_position", "vertex_normal", "vertex_uv" })
            if (d.TryGetValue(t, out var fv)) fv.AllowFragment = false;
        // every value node that works in the Fragment stage also works inside the per-light Light stage ...
        foreach (var def in d.Values)
            if (def.AllowFragment && !def.IsMaster && def.Category != "Light" && def.Category != "Post" && def.Category != "Sky") def.AllowLight = true;
        // ... and the light specific inputs / Light Output exist only in the Light stage
        foreach (var def in d.Values)
            if (def.Category == "Light") { def.AllowVertex = false; def.AllowFragment = false; def.AllowLight = true; }
        if (d.TryGetValue(ShaderGraphData.LightMasterType, out var lm)) { lm.AllowVertex = false; lm.AllowFragment = false; lm.AllowLight = true; }
        return d;
    }

    // ------------------------------------------------------------------ type resolution (dynamic ports)
    static ShaderPortType Clean(ShaderPortType t) => t == ShaderPortType.Dynamic ? ShaderPortType.Float : t;
    public static ShaderPortType Widest(ShaderPortType a, ShaderPortType b) => (ShaderPortType)Math.Max((int)Clean(a), (int)Clean(b));

    /// <summary>Resolved type of a port; Dynamic ports take the type of what is connected to them.</summary>
    public static ShaderPortType PortType(ShaderGraphData g, int nodeId, bool output, int portIndex, int depth = 0)
    {
        if (g == null || depth > 48) return ShaderPortType.Float;
        var node = g.FindNode(nodeId);
        if (node == null) return ShaderPortType.Float;
        var def = GetDef(node.Type);
        if (def == null) return ShaderPortType.Float;
        if (!output)
        {
            if (portIndex < 0 || portIndex >= def.Inputs.Length) return ShaderPortType.Float;
            var pt = def.Inputs[portIndex].Type;
            if (pt != ShaderPortType.Dynamic) return pt;
            var src = g.InputEdge(nodeId, portIndex);
            if (src != null) return PortType(g, src.From, true, src.FromPort, depth + 1);
            return shaderDefaultDynamicInput(node, portIndex);
        }
        if (portIndex < 0 || portIndex >= def.Outputs.Length) return ShaderPortType.Float;
        var ot = def.Outputs[portIndex].Type;
        if (ot != ShaderPortType.Dynamic) return ot;
        return DynamicOutputType(g, node, def, depth);
    }

    static ShaderPortType shaderDefaultDynamicInput(ShaderNode node, int portIndex) => ShaderPortType.Float;

    static ShaderPortType DynamicOutputType(ShaderGraphData g, ShaderNode node, ShaderNodeDef def, int depth)
    {
        switch (node.Type)
        {
            case "property":
                var prop = g.FindProperty(node.GetString("prop"));
                return prop != null && !prop.IsTexture ? prop.PortType : ShaderPortType.Float;
            case "add": case "subtract": case "multiply": case "divide": case "power": case "minimum": case "maximum":
                return Widest(PortType(g, node.Id, false, 0, depth + 1), PortType(g, node.Id, false, 1, depth + 1));
            case "lerp":
                return Widest(PortType(g, node.Id, false, 0, depth + 1), PortType(g, node.Id, false, 1, depth + 1));
            case "saturate": case "oneminus": case "negate": case "abs": case "sin": case "cos": case "fract": case "floor":
                return Clean(PortType(g, node.Id, false, 0, depth + 1));
            default:
                return ShaderPortType.Float;
        }
    }

    /// <summary>Resolved type of an output port (outputs are mostly statically typed; helper for the editor).</summary>
    public static ShaderPortType OutputType(ShaderGraphData g, ShaderNode node, int portIndex)
    {
        if (node == null) return ShaderPortType.Float;
        var def = GetDef(node.Type);
        if (def == null || portIndex < 0 || portIndex >= def.Outputs.Length) return ShaderPortType.Float;
        var t = def.Outputs[portIndex].Type;
        if (t != ShaderPortType.Dynamic) return t;
        return DynamicOutputType(g, node, def, 0);
    }

    public static Color PortColor(ShaderPortType t) => t switch
    {
        ShaderPortType.Float => Color.Hex(0x8BD46A),
        ShaderPortType.Vec2 => Color.Hex(0x56C6D9),
        ShaderPortType.Vec3 => Color.Hex(0xE5C34F),
        ShaderPortType.Vec4 => Color.Hex(0xE27BD8),
        _ => Color.Hex(0xB9B9B9),
    };

    public static string PortTypeName(ShaderPortType t) => t switch
    {
        ShaderPortType.Float => "Float",
        ShaderPortType.Vec2 => "Vector 2",
        ShaderPortType.Vec3 => "Vector 3",
        ShaderPortType.Vec4 => "Vector 4 / Color",
        _ => "Dynamic",
    };

    public static Color CategoryColor(string cat) => cat switch
    {
        "Input" => Color.Hex(0x35597A),
        "Light" => Color.Hex(0xA0692E),
        "Property" => Color.Hex(0x3F6B46),
        "Constant" => Color.Hex(0x6B5836),
        "Math" => Color.Hex(0x4B4B58),
        "Vector" => Color.Hex(0x3C5E66),
        "Texture" => Color.Hex(0x6B3F5C),
        "Master" => Color.Hex(0x7A3A3A),
        _ => Color.Hex(0x444444),
    };

    /// <summary>Header text for a node ("Property · _BaseColor", "Float · 0.5", …).</summary>
    public static string NodeTitle(ShaderGraphData g, ShaderNode node)
    {
        var def = GetDef(node?.Type);
        if (def == null) return node?.Type ?? "?";
        switch (node.Type)
        {
            case "property": { var p = g.FindProperty(node.GetString("prop")); return "Property · " + (p != null ? p.Name : "(none)"); }
            case "sample_tex": { var p = g.FindProperty(node.GetString("tex")); return "Sample 2D · " + (p != null ? p.Name : "(none)"); }
            case "const_float": return "Float · " + ShaderGraphData.Fmt(node.GetFloat("value", 0f));
            case "const_vec2": return "Vector 2 · (" + ShaderGraphData.Fmt(node.GetFloat("x")) + ", " + ShaderGraphData.Fmt(node.GetFloat("y")) + ")";
            case "const_vec3": return "Vector 3 · (" + ShaderGraphData.Fmt(node.GetFloat("x")) + ", " + ShaderGraphData.Fmt(node.GetFloat("y")) + ", " + ShaderGraphData.Fmt(node.GetFloat("z")) + ")";
            case "const_color": return "Color";
            default: return def.Title;
        }
    }

    /// <summary>Initializes the parameters of a freshly created node with sensible defaults (first matching property, mid-range constants).</summary>
    public static void InitNodeParams(ShaderGraphData g, ShaderNode n)
    {
        switch (n.Type)
        {
            case "property":
                n.Set("prop", g.Properties.FirstOrDefault(p => !p.IsTexture)?.Name ?? "");
                break;
            case "sample_tex":
                n.Set("tex", g.Properties.FirstOrDefault(p => p.IsTexture)?.Name ?? "");
                break;
            case "const_float": n.Set("value", 0.5f); break;
            case "const_vec2": n.Set("x", 0.5f); n.Set("y", 0.5f); break;
            case "const_vec3": n.Set("x", 0.5f); n.Set("y", 0.5f); n.Set("z", 0.5f); break;
            case "const_color": n.Set("r", 1f); n.Set("g", 1f); n.Set("b", 1f); n.Set("a", 1f); break;
        }
    }

    /// <summary>Fills in missing required parameters of a node restored from JSON / clipboard (keeps explicit values).</summary>
    public static void InitNodeParamsForMissing(ShaderGraphData g, ShaderNode n)
    {
        if (n.Type == "property" && string.IsNullOrEmpty(n.GetString("prop"))) n.Set("prop", g.Properties.FirstOrDefault(p => !p.IsTexture)?.Name ?? "");
        else if (n.Type == "sample_tex" && string.IsNullOrEmpty(n.GetString("tex"))) n.Set("tex", g.Properties.FirstOrDefault(p => p.IsTexture)?.Name ?? "");
    }

    public static string PrettyName(string refName)
    {
        if (string.IsNullOrEmpty(refName)) return "";
        string s = refName.TrimStart('_');
        if (s.Length == 0) return refName;
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (i > 0 && char.IsUpper(c) && !char.IsUpper(s[i - 1]) && s[i - 1] != ' ') sb.Append(' ');
            sb.Append(c);
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ templates
    public static ShaderProperty PropColor(string name, Color c, string display = null) =>
        new() { Name = name, Display = display ?? PrettyName(name), Type = "Color", Color = c };
    public static ShaderProperty PropFloat(string name, float v, float min = 0f, float max = 1f, string display = null) =>
        new() { Name = name, Display = display ?? PrettyName(name), Type = "Float", Float = v, Min = min, Max = max };
    public static ShaderProperty PropVec2(string name, float x, float y, string display = null) =>
        new() { Name = name, Display = display ?? PrettyName(name), Type = "Vector2", Vector = new Vector2(x, y) };
    public static ShaderProperty PropTexture(string name, string display = null) =>
        new() { Name = name, Display = display ?? PrettyName(name), Type = "Texture2D" };

    /// <summary>Default PBR graph: Base Color × texture, Metallic, Smoothness and Alpha from the texture.</summary>
    public static ShaderGraphData CreateDefaultGraph(string name)
    {
        var g = new ShaderGraphData { Name = name };
        g.Properties.Add(PropColor("_BaseColor", new Color(0.8f, 0.8f, 0.8f, 1f)));
        g.Properties.Add(PropFloat("_Metallic", 0f));
        g.Properties.Add(PropFloat("_Smoothness", 0.5f));
        g.Properties.Add(PropTexture("_MainTex"));

        var master = new ShaderNode { Id = 0, Type = ShaderGraphData.MasterType, Stage = ShaderStages.Fragment, X = 500, Y = 120 };
        g.Nodes.Add(master);
        g.NextNodeId = 1;
        var pBase = g.AddNode("property", 40, 40); pBase.Set("prop", "_BaseColor");
        var pMetal = g.AddNode("property", 40, 110); pMetal.Set("prop", "_Metallic");
        var pSmooth = g.AddNode("property", 40, 180); pSmooth.Set("prop", "_Smoothness");
        var sample = g.AddNode("sample_tex", 40, 260); sample.Set("tex", "_MainTex");
        var mul = g.AddNode("multiply", 280, 110);
        g.Connect(pBase.Id, 0, mul.Id, 0);
        g.Connect(sample.Id, 0, mul.Id, 1);
        g.Connect(mul.Id, 0, 0, 0);
        g.Connect(pMetal.Id, 0, 0, 2);
        g.Connect(pSmooth.Id, 0, 0, 3);
        g.Connect(sample.Id, 4, 0, 1);
        g.EnsureVertexMaster(); // empty vertex stage: pass-through mesh Position / Normal / UV
        g.EnsureLightMaster();  // empty light stage: built-in PBR lighting
        return g;
    }

    /// <summary>Showcase graph: textured metallic base with an animated Fresnel rim emission (Time driven).</summary>
    public static ShaderGraphData CreateRimGraph(string name)
    {
        var g = new ShaderGraphData { Name = name };
        g.Properties.Add(PropColor("_BaseColor", new Color(0.30f, 0.36f, 0.48f, 1f)));
        g.Properties.Add(PropTexture("_MainTex"));
        g.Properties.Add(PropFloat("_Metallic", 0.25f));
        g.Properties.Add(PropFloat("_Smoothness", 0.72f));
        g.Properties.Add(PropColor("_RimColor", new Color(0.25f, 0.78f, 1.0f, 1f)));
        g.Properties.Add(PropFloat("_RimPower", 2.6f, 0.5f, 8f));
        g.Properties.Add(PropFloat("_PulseSpeed", 2.4f, 0f, 10f));
        g.Properties.Add(PropFloat("_PulseAmount", 0.65f, 0f, 2f));
        g.Properties.Add(PropFloat("_WaveAmount", 0.02f, 0f, 0.25f));

        g.Nodes.Add(new ShaderNode { Id = 0, Type = ShaderGraphData.MasterType, X = 590, Y = 150 });
        g.NextNodeId = 1;

        // column 1: properties & inputs
        var pBase = g.AddNode("property", 10, 10); pBase.Set("prop", "_BaseColor");
        var sample = g.AddNode("sample_tex", 10, 75); sample.Set("tex", "_MainTex");
        var pMetal = g.AddNode("property", 10, 215); pMetal.Set("prop", "_Metallic");
        var pSmooth = g.AddNode("property", 10, 275); pSmooth.Set("prop", "_Smoothness");
        var pRimColor = g.AddNode("property", 10, 335); pRimColor.Set("prop", "_RimColor");
        var pRimPower = g.AddNode("property", 10, 395); pRimPower.Set("prop", "_RimPower");
        var fresnel = g.AddNode("fresnel", 10, 455);
        var time = g.AddNode("time", 10, 560);
        var pSpeed = g.AddNode("property", 10, 620); pSpeed.Set("prop", "_PulseSpeed");
        var pAmount = g.AddNode("property", 10, 680); pAmount.Set("prop", "_PulseAmount");

        // column 2: base color * texture
        var mulBase = g.AddNode("multiply", 215, 40);
        g.Connect(pBase.Id, 0, mulBase.Id, 0);
        g.Connect(sample.Id, 0, mulBase.Id, 1);
        g.Connect(mulBase.Id, 0, 0, 0);

        // pulse = base + sin(time * speed) * amount  (always positive so the rim breathes instead of going negative)
        var mulTime = g.AddNode("multiply", 215, 570);
        g.Connect(time.Id, 0, mulTime.Id, 0);
        g.Connect(pSpeed.Id, 0, mulTime.Id, 1);
        var sine = g.AddNode("sin", 390, 570);
        g.Connect(mulTime.Id, 0, sine.Id, 0);
        var mulPulse = g.AddNode("multiply", 390, 630);
        g.Connect(sine.Id, 0, mulPulse.Id, 0);
        g.Connect(pAmount.Id, 0, mulPulse.Id, 1);
        var pulseBase = g.AddNode("const_float", 215, 660); pulseBase.Set("value", 0.75f);
        var addPulse = g.AddNode("add", 545, 625);
        g.Connect(mulPulse.Id, 0, addPulse.Id, 0);
        g.Connect(pulseBase.Id, 0, addPulse.Id, 1);

        // rim = fresnel * rimColor * pulse  → emission
        g.Connect(pRimPower.Id, 0, fresnel.Id, 2);
        var mulRim = g.AddNode("multiply", 215, 410);
        g.Connect(fresnel.Id, 0, mulRim.Id, 0);
        g.Connect(pRimColor.Id, 0, mulRim.Id, 1);
        var mulEmission = g.AddNode("multiply", 390, 390);
        g.Connect(mulRim.Id, 0, mulEmission.Id, 0);
        g.Connect(addPulse.Id, 0, mulEmission.Id, 1);
        g.Connect(mulEmission.Id, 0, 0, 5);

        // metallic / smoothness / alpha (fragment stage)
        g.Connect(pMetal.Id, 0, 0, 2);
        g.Connect(pSmooth.Id, 0, 0, 3);
        g.Connect(sample.Id, 4, 0, 1);

        // ---- vertex stage: subtle breathing ripple along the mesh normals (Position += Normal * sin(Time * PulseSpeed) * WaveAmount)
        var vmaster = g.AddNode(ShaderGraphData.VertexMasterType, 560, 180, ShaderStages.Vertex);
        var vTime = g.AddNode("time", 10, 20, ShaderStages.Vertex);
        var vSpeed = g.AddNode("property", 10, 90, ShaderStages.Vertex); vSpeed.Set("prop", "_PulseSpeed");
        var vMulTime = g.AddNode("multiply", 190, 50, ShaderStages.Vertex);
        var vSin = g.AddNode("sin", 350, 50, ShaderStages.Vertex);
        var vWave = g.AddNode("property", 10, 170, ShaderStages.Vertex); vWave.Set("prop", "_WaveAmount");
        var vMulWave = g.AddNode("multiply", 350, 130, ShaderStages.Vertex);
        var vNormal = g.AddNode("vertex_normal", 10, 250, ShaderStages.Vertex);
        var vMulDisp = g.AddNode("multiply", 190, 240, ShaderStages.Vertex);
        var vPos = g.AddNode("vertex_position", 10, 330, ShaderStages.Vertex);
        var vAdd = g.AddNode("add", 350, 310, ShaderStages.Vertex);
        g.Connect(vTime.Id, 0, vMulTime.Id, 0);
        g.Connect(vSpeed.Id, 0, vMulTime.Id, 1);
        g.Connect(vMulTime.Id, 0, vSin.Id, 0);
        g.Connect(vSin.Id, 0, vMulWave.Id, 0);
        g.Connect(vWave.Id, 0, vMulWave.Id, 1);
        g.Connect(vNormal.Id, 0, vMulDisp.Id, 0);
        g.Connect(vMulWave.Id, 0, vMulDisp.Id, 1);
        g.Connect(vPos.Id, 0, vAdd.Id, 0);
        g.Connect(vMulDisp.Id, 0, vAdd.Id, 1);
        g.Connect(vAdd.Id, 0, vmaster.Id, 0);
        g.EnsureLightMaster(); // empty light stage: built-in PBR lighting
        return g;
    }
}
