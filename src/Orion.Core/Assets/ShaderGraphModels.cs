using System.Globalization;
using System.Text.Json.Nodes;

namespace Orion;

/// <summary>Value type carried by a shader graph port (WGSL float / vec2f / vec3f / vec4f). Dynamic ports take the type of whatever is connected.</summary>
public enum ShaderPortType { Float = 0, Vec2 = 1, Vec3 = 2, Vec4 = 3, Dynamic = 4 }

/// <summary>An exposed shader property (shown on materials using the graph, like Unity Shader Graph's Blackboard).</summary>
public sealed class ShaderProperty
{
    public string Name = "_Property";      // reference name (used by Property nodes and material values)
    public string Display = "Property";   // label shown on the material inspector
    public string Type = "Float";         // Float / Color / Vector2 / Texture2D
    public float Float = 0f, Min = 0f, Max = 1f;
    public Color Color = Color.white;
    public Vector2 Vector = Vector2.zero;

    public static readonly string[] Types = { "Float", "Color", "Vector2", "Texture2D" };

    public string Label => string.IsNullOrEmpty(Display) ? Name : Display;
    public bool IsTexture => Type == "Texture2D";

    public ShaderPortType PortType => Type switch
    {
        "Color" => ShaderPortType.Vec4,
        "Vector2" => ShaderPortType.Vec2,
        _ => ShaderPortType.Float,
    };

    /// <summary>Default value as a vec4 (Float: x, Color: rgba, Vector2: xy, Texture: zero).</summary>
    public Vector4 DefaultVector()
    {
        switch (Type)
        {
            case "Color": return new Vector4(Color.r, Color.g, Color.b, Color.a);
            case "Vector2": return new Vector4(Vector.x, Vector.y, 0, 0);
            case "Float": return new Vector4(Float, 0, 0, 0);
            default: return Vector4.zero;
        }
    }

    public Vector4 ValueOf(MaterialData mat)
    {
        Vector4 v = DefaultVector();
        if (mat != null && mat.Props != null && mat.Props.TryGetValue(Name, out var mv)) v = mv;
        return v;
    }

    public ShaderProperty Clone() => (ShaderProperty)MemberwiseClone();

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["name"] = Name, ["display"] = Display, ["type"] = Type,
            ["float"] = Float, ["min"] = Min, ["max"] = Max,
            ["color"] = new JsonArray(Color.r, Color.g, Color.b, Color.a),
            ["vector"] = new JsonArray(Vector.x, Vector.y),
        };
        return o;
    }

    public static ShaderProperty FromJson(JsonObject o)
    {
        var p = new ShaderProperty();
        if (o == null) return p;
        p.Name = (string)o["name"] ?? p.Name;
        p.Display = (string)o["display"] ?? p.Name;
        p.Type = (string)o["type"] ?? "Float";
        if (o["float"] != null) p.Float = (float)o["float"];
        if (o["min"] != null) p.Min = (float)o["min"];
        if (o["max"] != null) p.Max = (float)o["max"];
        if (o["color"] is JsonArray c && c.Count >= 3) p.Color = new Color((float)c[0], (float)c[1], (float)c[2], c.Count > 3 ? (float)c[3] : 1f);
        if (o["vector"] is JsonArray v && v.Count >= 2) p.Vector = new Vector2((float)v[0], (float)v[1]);
        return p;
    }
}

/// <summary>A node placed on the graph canvas. Parameters are stored as a small JSON object (numbers / strings / bools).</summary>
public sealed class ShaderNode
{
    public int Id;
    public string Type = "";
    /// <summary>Shader stage this node belongs to: "fragment" (default), "vertex" or "light".</summary>
    public string Stage = ShaderStages.Fragment;
    public float X, Y;
    public JsonObject Params = new();

    public float GetFloat(string key, float def = 0f)
    {
        try { if (Params[key] is JsonNode n) return (float)n; } catch { }
        return def;
    }
    public int GetInt(string key, int def = 0)
    {
        try { if (Params[key] is JsonNode n) return (int)n; } catch { }
        return def;
    }
    public bool GetBool(string key, bool def = false)
    {
        try { if (Params[key] is JsonNode n) return (bool)n; } catch { }
        return def;
    }
    public string GetString(string key, string def = "")
    {
        try { if (Params[key] is JsonValue v && v.TryGetValue<string>(out var s)) return s ?? def; } catch { }
        return def;
    }
    public void Set(string key, JsonNode value) { if (value == null) Params.Remove(key); else Params[key] = value; }
    public void Set(string key, float value) => Params[key] = value;
    public void Set(string key, string value) => Params[key] = value ?? "";
    public void Set(string key, bool value) => Params[key] = value;

    public ShaderNode Clone() => new() { Id = Id, Type = Type, Stage = Stage, X = X, Y = Y, Params = (JsonObject)(Params?.DeepClone() ?? new JsonObject()) };

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["id"] = Id, ["type"] = Type, ["stage"] = ShaderStages.Normalize(Stage), ["x"] = X, ["y"] = Y };
        var p = new JsonObject();
        if (Params != null) foreach (var kv in Params) p[kv.Key] = kv.Value?.DeepClone();
        o["params"] = p;
        return o;
    }

    public static ShaderNode FromJson(JsonObject o)
    {
        var n = new ShaderNode();
        if (o == null) return n;
        n.Id = o["id"] != null ? (int)o["id"] : 0;
        n.Type = (string)o["type"] ?? "";
        n.Stage = ShaderStages.Normalize((string)o["stage"]);
        if (o["x"] != null) n.X = (float)o["x"];
        if (o["y"] != null) n.Y = (float)o["y"];
        if (o["params"] is JsonObject p) foreach (var kv in p) n.Params[kv.Key] = kv.Value?.DeepClone();
        // stage is implied by the output node types (keeps hand-edited / legacy files consistent)
        if (n.Type == ShaderGraphData.MasterType || n.Type == ShaderGraphData.PostMasterType || n.Type == ShaderGraphData.SkyMasterType) n.Stage = ShaderStages.Fragment;
        else if (n.Type == ShaderGraphData.VertexMasterType) n.Stage = ShaderStages.Vertex;
        else if (n.Type == ShaderGraphData.LightMasterType) n.Stage = ShaderStages.Light;
        return n;
    }
}

/// <summary>Shader stages (Godot VisualShader-like functions): each stage owns a separate node graph sharing the exposed properties.
/// <see cref="Light"/> is the per-light custom lighting stage (equivalent to Godot's <c>light()</c> function): its graph is
/// evaluated for every clustered light instead of the built-in PBR BRDF.</summary>
public static class ShaderStages
{
    public const string Fragment = "fragment";
    public const string Vertex = "vertex";
    /// <summary>Per-light custom lighting stage (Godot's light() function): runs once per clustered light.</summary>
    public const string Light = "light";
    public static readonly string[] All = { Fragment, Vertex, Light };
    /// <summary>Every stage name defined by the format, including reserved ones (JSON schema validation / forward compatibility).</summary>
    public static readonly string[] Known = { Fragment, Vertex, Light };
    public static bool IsKnown(string s) => s == Fragment || s == Vertex || s == Light;
    public static string Normalize(string s) => s == Vertex ? Vertex : s == Light ? Light : Fragment;
    public static string Title(string s) => s == Vertex ? "Vertex" : s == Light ? "Light" : "Fragment";
    public static string WgslPrefix(string s) => s == Vertex ? "Vertex" : s == Light ? "Light" : "Fragment";
}

/// <summary>Render state modes of a Shader Graph (Godot <c>render_mode</c> analogue). Modes are stored as a list of known
/// keywords in <see cref="ShaderGraphData.RenderModes"/>; unknown keywords are ignored with a warning when compiling.</summary>
public static class ShaderRenderModes
{
    public const string Unshaded = "unshaded";                       // output albedo (+ emission), skip lights / ambient / fog
    public const string AmbientLightDisabled = "ambient_light_disabled"; // skip sky ambient + environment specular
    public const string ShadowsDisabled = "shadows_disabled";        // ignore real-time shadows in this material
    public const string FogDisabled = "fog_disabled";                // skip exponential distance fog
    public const string CullBack = "cull_back";                      // default: cull back faces (overrides material Double Sided)
    public const string CullFront = "cull_front";                    // cull front faces
    public const string CullDisabled = "cull_disabled";              // draw both faces (overrides material Double Sided)
    public const string DepthDrawOpaque = "depth_draw_opaque";       // default: depth written only by opaque materials
    public const string DepthDrawAlways = "depth_draw_always";       // write depth even when blended
    public const string DepthDrawNever = "depth_draw_never";         // never write depth
    public const string DepthTestDisabled = "depth_test_disabled";   // always pass depth test
    public const string BlendMix = "blend_mix";                      // default alpha blend for transparent materials
    public const string BlendAdd = "blend_add";                      // additive (forces the transparent pass)
    public const string BlendSub = "blend_sub";                      // subtractive (forces the transparent pass)
    public const string BlendMul = "blend_mul";                      // multiplicative (forces the transparent pass)

    public static readonly string[] All =
    {
        Unshaded, AmbientLightDisabled, ShadowsDisabled, FogDisabled,
        CullBack, CullFront, CullDisabled,
        DepthDrawOpaque, DepthDrawAlways, DepthDrawNever, DepthTestDisabled,
        BlendMix, BlendAdd, BlendSub, BlendMul,
    };

    public static bool IsKnown(string s) => !string.IsNullOrEmpty(s) && Array.IndexOf(All, s) >= 0;

    public static string Description(string s) => s switch
    {
        Unshaded => "Output Base Color + Emission only (no lights, ambient or fog).",
        AmbientLightDisabled => "Skip sky ambient + environment specular; direct lights still apply.",
        ShadowsDisabled => "Ignore real-time shadows for this material.",
        FogDisabled => "Do not apply distance fog.",
        CullBack => "Cull back faces (overrides the material's Double Sided flag).",
        CullFront => "Cull front faces.",
        CullDisabled => "Render both faces (overrides the material's Double Sided flag).",
        DepthDrawOpaque => "Write depth for opaque materials only (default).",
        DepthDrawAlways => "Write depth even when the material is blended.",
        DepthDrawNever => "Never write depth.",
        DepthTestDisabled => "Always pass the depth test.",
        BlendMix => "Alpha blending for transparent materials (default).",
        BlendAdd => "Additive blending (renders in the transparent pass).",
        BlendSub => "Subtractive blending (renders in the transparent pass).",
        BlendMul => "Multiplicative blending (renders in the transparent pass).",
        _ => "",
    };

    public static IEnumerable<string> NormalizeList(IEnumerable<string> modes)
    {
        var seen = new HashSet<string>();
        foreach (var m in modes ?? Array.Empty<string>())
        {
            string k = (m ?? "").Trim().ToLowerInvariant();
            if (!IsKnown(k) || !seen.Add(k)) continue;
            yield return k;
        }
    }
}

/// <summary>Shader types of a Shader Graph asset (Godot shader_type analogue). Only <see cref="Spatial"/> is compiled today;
/// <see cref="Post"/> (full-screen post process) and <see cref="Sky"/> are reserved for R6. Existing files default to spatial.</summary>
public static class ShaderTypes
{
    public const string Spatial = "spatial";
    /// <summary>Reserved (R6): full-screen post-processing pass graph.</summary>
    public const string Post = "post";
    /// <summary>Reserved (R6): procedural sky graph.</summary>
    public const string Sky = "sky";
    public static readonly string[] All = { Spatial, Post, Sky };
    public static string Normalize(string s) => s == Post ? Post : s == Sky ? Sky : Spatial;
}

public sealed class ShaderEdge
{
    public int From, FromPort, To, ToPort;
    public ShaderEdge Clone() => new() { From = From, FromPort = FromPort, To = To, ToPort = ToPort };
    public JsonObject ToJson() => new() { ["from"] = From, ["fromPort"] = FromPort, ["to"] = To, ["toPort"] = ToPort };
    public static ShaderEdge FromJson(JsonObject o) => new()
    {
        From = o?["from"] != null ? (int)o["from"] : 0,
        FromPort = o?["fromPort"] != null ? (int)o["fromPort"] : 0,
        To = o?["to"] != null ? (int)o["to"] : 0,
        ToPort = o?["toPort"] != null ? (int)o["toPort"] : 0,
    };
}

/// <summary>A Shader Graph asset: exposed properties, nodes (id 0 = Fragment Master) and directed edges.</summary>
public sealed class ShaderGraphData
{
    public const int MasterNodeId = 0;
    public const string MasterType = "master";
    public const string VertexMasterType = "vertex_master";
    public const string LightMasterType = "light_master";
    /// <summary>Output node of a post-processing graph (shaderType "post").</summary>
    public const string PostMasterType = "post_master";
    /// <summary>Output node of a procedural sky graph (shaderType "sky").</summary>
    public const string SkyMasterType = "sky_master";
    /// <summary>Current schema version of the .shadergraph format (4 = adds post/sky graph types, keywords, custom functions).</summary>
    public const int CurrentVersion = 4;

    public string Name = "New Shader Graph";
    /// <summary>Schema version written to the asset (legacy files without the field load as version 1).</summary>
    public int Version = CurrentVersion;
    /// <summary>Shader type ("spatial" today; "post" / "sky" reserved for later graph types).</summary>
    public string ShaderType = ShaderTypes.Spatial;
    /// <summary>Godot-style render_mode keywords (see <see cref="ShaderRenderModes"/>): unshaded, cull_front, blend_add, ...</summary>
    public readonly List<string> RenderModes = new();
    /// <summary>Graph-level compile-time keyword variants (Godot shader_feature analogue). Materials enable a subset;
    /// the renderer compiles one shader variant per distinct keyword combination.</summary>
    public readonly List<string> Keywords = new();
    public int NextNodeId = 1;
    public readonly List<ShaderProperty> Properties = new();
    public readonly List<ShaderNode> Nodes = new();
    public readonly List<ShaderEdge> Edges = new();

    public bool HasRenderMode(string mode) => RenderModes.Contains(mode);
    public void SetRenderMode(string mode, bool on)
    {
        if (!ShaderRenderModes.IsKnown(mode)) return;
        if (on) { if (!RenderModes.Contains(mode)) RenderModes.Add(mode); }
        else RenderModes.Remove(mode);
    }

    public ShaderNode FindNode(int id)
    {
        for (int i = 0; i < Nodes.Count; i++) if (Nodes[i].Id == id) return Nodes[i];
        return null;
    }
    public ShaderNode Master => FindNode(MasterNodeId);
    public ShaderNode VertexMaster => Nodes.FirstOrDefault(n => n.Type == VertexMasterType);
    public ShaderNode LightMaster => Nodes.FirstOrDefault(n => n.Type == LightMasterType);
    public ShaderNode StageOutput(string stage)
    {
        stage = ShaderStages.Normalize(stage);
        return stage == ShaderStages.Vertex ? VertexMaster : stage == ShaderStages.Light ? LightMaster : Master;
    }
    public bool IsStageOutput(ShaderNode n) => n != null && (n.Type == MasterType || n.Type == VertexMasterType || n.Type == LightMasterType || n.Type == PostMasterType || n.Type == SkyMasterType);
    /// <summary>True when the Light stage overrides the built-in PBR BRDF (the Light Output has at least one connected input).</summary>
    public bool HasCustomLight
    {
        get
        {
            var lm = LightMaster;
            if (lm == null) return false;
            return Edges.Any(e => e.To == lm.Id);
        }
    }

    /// <summary>Adds the Vertex Output node when an older / hand-written graph has none (so the Vertex stage is editable).</summary>
    public ShaderNode EnsureVertexMaster()
    {
        var vm = VertexMaster;
        if (vm != null) { vm.Stage = ShaderStages.Vertex; return vm; }
        return AddNode(VertexMasterType, 520f, 120f, ShaderStages.Vertex);
    }

    /// <summary>Adds the Light Output node when an older / hand-written graph has none (so the Light stage is editable).</summary>
    public ShaderNode EnsureLightMaster()
    {
        var lm = LightMaster;
        if (lm != null) { lm.Stage = ShaderStages.Light; return lm; }
        return AddNode(LightMasterType, 520f, 120f, ShaderStages.Light);
    }

    public ShaderProperty FindProperty(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (var p in Properties) if (p.Name == name) return p;
        return null;
    }
    public int PropertyIndex(ShaderProperty prop) => Properties.IndexOf(prop);

    /// <summary>Uniform slot (0..15) of a non-texture property, or -1 for textures / unknown / out of range.</summary>
    public int UniformSlotOf(string name)
    {
        int slot = 0;
        foreach (var p in Properties)
        {
            if (p.IsTexture) continue;
            if (p.Name == name) return slot < 16 ? slot : -1;
            slot++;
        }
        return -1;
    }

    /// <summary>Texture binding slot (0..2) of a Texture2D property, or -1 for other types / unknown / out of range.</summary>
    public int TextureSlotOf(string name)
    {
        int slot = 0;
        foreach (var p in Properties)
        {
            if (!p.IsTexture) continue;
            if (p.Name == name) return slot < 3 ? slot : -1;
            slot++;
        }
        return -1;
    }

    public ShaderNode AddNode(string type, float x, float y, string stage = null)
    {
        int id = NextNodeId <= MasterNodeId ? MasterNodeId + 1 : NextNodeId;
        while (FindNode(id) != null) id++;
        NextNodeId = id + 1;
        string st = stage != null ? ShaderStages.Normalize(stage) : ShaderStages.Fragment;
        if (type == MasterType || type == PostMasterType || type == SkyMasterType) st = ShaderStages.Fragment;
        else if (type == VertexMasterType) st = ShaderStages.Vertex;
        else if (type == LightMasterType) st = ShaderStages.Light;
        var n = new ShaderNode { Id = id, Type = type, Stage = st, X = x, Y = y };
        Nodes.Add(n);
        return n;
    }

    public void RemoveNode(int id)
    {
        var n = FindNode(id);
        if (n == null || IsStageOutput(n)) return;
        Edges.RemoveAll(e => e.From == id || e.To == id);
        Nodes.RemoveAll(x => x.Id == id);
    }

    public void RemoveEdge(ShaderEdge e)
    {
        if (e != null) Edges.Remove(e);
    }

    /// <summary>Connects an output port to an input port of the same stage. An input accepts a single connection: older edges into it are replaced.</summary>
    public ShaderEdge Connect(int from, int fromPort, int to, int toPort)
    {
        if (from == to) return null;
        var fn = FindNode(from); var tn = FindNode(to);
        if (fn == null || tn == null) return null;
        if (ShaderStages.Normalize(fn.Stage) != ShaderStages.Normalize(tn.Stage)) return null; // nodes only connect within one stage
        Edges.RemoveAll(e => e.To == to && e.ToPort == toPort);
        var edge = new ShaderEdge { From = from, FromPort = fromPort, To = to, ToPort = toPort };
        Edges.Add(edge);
        return edge;
    }

    public bool HasInputEdge(int nodeId, int port) => Edges.Any(e => e.To == nodeId && e.ToPort == port);
    public ShaderEdge InputEdge(int nodeId, int port) => Edges.FirstOrDefault(e => e.To == nodeId && e.ToPort == port);

    public string UniquePropertyName(string baseName)
    {
        baseName = string.IsNullOrEmpty(baseName) ? "_Property" : baseName;
        string name = baseName; int n = 1;
        while (FindProperty(name) != null) name = baseName + n++;
        return name;
    }

    public ShaderGraphData Clone()
    {
        var g = new ShaderGraphData { Name = Name, Version = Version, ShaderType = ShaderType, NextNodeId = NextNodeId };
        foreach (var m in RenderModes) g.RenderModes.Add(m);
        foreach (var k in Keywords) g.Keywords.Add(k);
        foreach (var p in Properties) g.Properties.Add(p.Clone());
        foreach (var n in Nodes) g.Nodes.Add(n.Clone());
        foreach (var e in Edges) g.Edges.Add(e.Clone());
        return g;
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["name"] = Name, ["version"] = Version, ["shaderType"] = ShaderType, ["nextNodeId"] = NextNodeId };
        if (RenderModes.Count > 0)
        {
            var rm = new JsonArray();
            foreach (var m in RenderModes) rm.Add(m);
            o["renderModes"] = rm;
        }
        if (Keywords.Count > 0)
        {
            var ka = new JsonArray();
            foreach (var k in Keywords) ka.Add(k);
            o["keywords"] = ka;
        }
        var ps = new JsonArray();
        foreach (var p in Properties) ps.Add(p.ToJson());
        o["properties"] = ps;
        var ns = new JsonArray();
        foreach (var n in Nodes) ns.Add(n.ToJson());
        o["nodes"] = ns;
        var es = new JsonArray();
        foreach (var e in Edges) es.Add(e.ToJson());
        o["edges"] = es;
        return o;
    }

    public static ShaderGraphData FromJson(JsonObject o)
    {
        var g = new ShaderGraphData();
        if (o == null) return g;
        g.Name = (string)o["name"] ?? g.Name;
        g.Version = o["version"] != null ? (int)o["version"] : 1;
        g.ShaderType = ShaderTypes.Normalize((string)o["shaderType"]);
        if (o["renderModes"] is JsonArray rm)
        {
            var raw = new List<string>();
            foreach (var mn in rm) if (mn is JsonValue mv && mv.TryGetValue<string>(out var s)) raw.Add(s);
            foreach (var m in ShaderRenderModes.NormalizeList(raw)) g.RenderModes.Add(m);
        }
        if (o["keywords"] is JsonArray ka)
        {
            foreach (var kn in ka)
                if (kn is JsonValue kv && kv.TryGetValue<string>(out var ks) && !string.IsNullOrWhiteSpace(ks) && !g.Keywords.Contains(ks.Trim())) g.Keywords.Add(ks.Trim());
        }
        if (o["nextNodeId"] != null) g.NextNodeId = (int)o["nextNodeId"];
        if (o["properties"] is JsonArray ps) foreach (var pn in ps) if (pn is JsonObject po) g.Properties.Add(ShaderProperty.FromJson(po));
        if (o["nodes"] is JsonArray ns) foreach (var nn in ns) if (nn is JsonObject no) g.Nodes.Add(ShaderNode.FromJson(no));
        if (o["edges"] is JsonArray es) foreach (var en in es) if (en is JsonObject eo) g.Edges.Add(ShaderEdge.FromJson(eo));
        if (g.NextNodeId <= 0) g.NextNodeId = 1;
        foreach (var n in g.Nodes) if (n.Id >= g.NextNodeId) g.NextNodeId = n.Id + 1;
        string expectedMaster = g.ShaderType == ShaderTypes.Post ? PostMasterType : g.ShaderType == ShaderTypes.Sky ? SkyMasterType : MasterType;
        if (g.Master == null) g.Nodes.Add(new ShaderNode { Id = MasterNodeId, Type = expectedMaster, Stage = ShaderStages.Fragment, X = 560, Y = 80 });
        else
        {
            if (g.Master.Type != expectedMaster && (g.Master.Type == MasterType || g.Master.Type == PostMasterType || g.Master.Type == SkyMasterType)) g.Master.Type = expectedMaster;
            g.Master.Stage = ShaderStages.Fragment;
        }
        if (g.ShaderType == ShaderTypes.Spatial)
        {
            g.EnsureVertexMaster();
            g.EnsureLightMaster();
        }
        return g;
    }

    public static string Fmt(float v) => v.ToString("0.####", CultureInfo.InvariantCulture);
}
