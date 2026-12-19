using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orion;

/// <summary>Material asset data (also the inspector-editable surface).</summary>
public sealed class MaterialData
{
    public string Name = "New Material";
    public string Shader = "Standard";
    /// <summary>Unity-style rendering mode: "Opaque" (alpha ignored), "Cutout" (alpha test at AlphaCutoff), "Transparent" (alpha blending).</summary>
    public string RenderingMode = "Opaque";
    public Color AlbedoColor = new(0.8f, 0.8f, 0.8f, 1f);
    public float Metallic = 0f;
    public float Smoothness = 0.5f;
    public Color EmissionColor = Color.black;
    public float EmissionIntensity = 0f;
    public float NormalScale = 1f;
    public float OcclusionStrength = 1f;
    public Vector2 Tiling = Vector2.one;
    public Vector2 Offset = Vector2.zero;
    public string AlbedoMap = "";
    public string NormalMap = "";
    public string OrmMap = "";
    /// <summary>Optional emission texture (sRGB), multiplied with EmissionColor * EmissionIntensity (glTF emissiveTexture).</summary>
    public string EmissiveMap = "";
    public float AlphaCutoff = 0.5f;
    public bool DoubleSided = false;
    /// <summary>Values of the exposed properties of a Shader Graph shader (Float in .x, Color in rgba, Vector2 in .xy). Missing entries use the graph defaults.</summary>
    public readonly Dictionary<string, Vector4> Props = new();
    /// <summary>Texture2D property assignments of a Shader Graph shader (property name -> texture asset GUID).</summary>
    public readonly Dictionary<string, string> Textures = new();
    /// <summary>Enabled compile-time keywords of a Shader Graph (subset of the graph's Keywords); selects the compiled shader variant.</summary>
    public readonly List<string> Keywords = new();

    public bool IsStandardShader => string.IsNullOrEmpty(Shader) || Shader == "Standard";
    public static readonly string[] ShaderNames = { "Standard" };
    public static readonly string[] RenderingModeNames = { "Opaque", "Cutout", "Transparent" };
    public static int RenderingModeIndex(string mode) => mode == "Cutout" ? 1 : mode == "Transparent" ? 2 : 0;

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["name"] = Name, ["shader"] = Shader,
            ["renderingMode"] = RenderingMode,
            ["albedoColor"] = new JsonArray(AlbedoColor.r, AlbedoColor.g, AlbedoColor.b, AlbedoColor.a),
            ["metallic"] = Metallic, ["smoothness"] = Smoothness,
            ["emissionColor"] = new JsonArray(EmissionColor.r, EmissionColor.g, EmissionColor.b),
            ["emissionIntensity"] = EmissionIntensity, ["normalScale"] = NormalScale, ["occlusionStrength"] = OcclusionStrength,
            ["tiling"] = new JsonArray(Tiling.x, Tiling.y), ["offset"] = new JsonArray(Offset.x, Offset.y),
            ["albedoMap"] = AlbedoMap ?? "", ["normalMap"] = NormalMap ?? "", ["ormMap"] = OrmMap ?? "", ["emissiveMap"] = EmissiveMap ?? "",
            ["alphaCutoff"] = AlphaCutoff, ["doubleSided"] = DoubleSided,
        };
        if (Props.Count > 0)
        {
            var po = new JsonObject();
            foreach (var kv in Props) po[kv.Key] = new JsonArray(kv.Value.x, kv.Value.y, kv.Value.z, kv.Value.w);
            o["graphProps"] = po;
        }
        if (Textures.Count > 0)
        {
            var to = new JsonObject();
            foreach (var kv in Textures) to[kv.Key] = kv.Value ?? "";
            o["graphTextures"] = to;
        }
        if (Keywords.Count > 0)
        {
            var ka = new JsonArray();
            foreach (var k in Keywords) ka.Add(k);
            o["keywords"] = ka;
        }
        return o;
    }

    public static MaterialData FromJson(JsonObject o)
    {
        var m = new MaterialData();
        if (o == null) return m;
        m.Name = (string)o["name"] ?? m.Name; m.Shader = (string)o["shader"] ?? "Standard";
        if (o["albedoColor"] is JsonArray a && a.Count >= 3) m.AlbedoColor = new Color((float)a[0], (float)a[1], (float)a[2], a.Count > 3 ? (float)a[3] : 1f);
        // legacy materials have no "renderingMode": infer it from the albedo alpha like the old renderer did
        m.RenderingMode = o["renderingMode"] != null ? ((string)o["renderingMode"] ?? "Opaque") : (m.AlbedoColor.a < 0.995f ? "Transparent" : "Opaque");
        if (o["metallic"] != null) m.Metallic = (float)o["metallic"];
        if (o["smoothness"] != null) m.Smoothness = (float)o["smoothness"];
        if (o["emissionColor"] is JsonArray e && e.Count >= 3) m.EmissionColor = new Color((float)e[0], (float)e[1], (float)e[2], 1f);
        if (o["emissionIntensity"] != null) m.EmissionIntensity = (float)o["emissionIntensity"];
        if (o["normalScale"] != null) m.NormalScale = (float)o["normalScale"];
        if (o["occlusionStrength"] != null) m.OcclusionStrength = (float)o["occlusionStrength"];
        if (o["tiling"] is JsonArray t && t.Count >= 2) m.Tiling = new Vector2((float)t[0], (float)t[1]);
        if (o["offset"] is JsonArray off && off.Count >= 2) m.Offset = new Vector2((float)off[0], (float)off[1]);
        m.AlbedoMap = (string)o["albedoMap"] ?? ""; m.NormalMap = (string)o["normalMap"] ?? ""; m.OrmMap = (string)o["ormMap"] ?? "";
        m.EmissiveMap = (string)o["emissiveMap"] ?? "";
        if (o["alphaCutoff"] != null) m.AlphaCutoff = (float)o["alphaCutoff"];
        if (o["doubleSided"] != null) m.DoubleSided = (bool)o["doubleSided"];
        if (o["graphProps"] is JsonObject gp)
            foreach (var kv in gp)
                if (kv.Value is JsonArray ga && ga.Count >= 4) m.Props[kv.Key] = new Vector4((float)ga[0], (float)ga[1], (float)ga[2], (float)ga[3]);
        if (o["graphTextures"] is JsonObject gt)
            foreach (var kv in gt)
                if (kv.Value is JsonValue gv && gv.TryGetValue<string>(out var gs)) m.Textures[kv.Key] = gs ?? "";
        if (o["keywords"] is JsonArray kwa)
            foreach (var kn in kwa)
                if (kn is JsonValue kv && kv.TryGetValue<string>(out var ks) && !string.IsNullOrWhiteSpace(ks) && !m.Keywords.Contains(ks.Trim())) m.Keywords.Add(ks.Trim());
        return m;
    }
}

public enum KeyInterpolation { Smooth = 0, Linear = 1, Constant = 2 }

public struct Keyframe
{
    public float Time, Value, InTangent, OutTangent;
    public KeyInterpolation Interpolation;
    public Keyframe(float time, float value, float inTangent = 0, float outTangent = 0, KeyInterpolation interp = KeyInterpolation.Smooth)
    { Time = time; Value = value; InTangent = inTangent; OutTangent = outTangent; Interpolation = interp; }
}

/// <summary>Unity-style animation curve with Hermite (smooth), linear and constant segments. Tangents are value units per second.</summary>
public sealed class AnimationCurve
{
    public readonly List<Keyframe> Keys = new();

    public AnimationCurve() { }
    public AnimationCurve(params (float time, float value)[] keys) { foreach (var k in keys) Keys.Add(new Keyframe(k.time, k.value)); SmoothTangents(); }

    public Keyframe AddKey(float time, float value)
    {
        var k = new Keyframe(time, value);
        Keys.Add(k); Sort(); return k;
    }
    public void Sort() => Keys.Sort((a, b) => a.Time.CompareTo(b.Time));

    public void SmoothTangents()
    {
        Sort();
        for (int i = 0; i < Keys.Count; i++)
        {
            var k = Keys[i];
            float slope;
            if (i == 0 || i == Keys.Count - 1) slope = 0f;
            else
            {
                var p = Keys[i - 1]; var n = Keys[i + 1];
                slope = MathF.Abs(n.Time - p.Time) > 1e-5f ? (n.Value - p.Value) / (n.Time - p.Time) : 0f;
                // flatten at local extrema (Unity-like)
                if ((k.Value - p.Value) * (n.Value - k.Value) <= 0f) slope = 0f;
            }
            k.InTangent = slope; k.OutTangent = slope;
            Keys[i] = k;
        }
    }

    public float Evaluate(float time)
    {
        int n = Keys.Count;
        if (n == 0) return 0f;
        if (n == 1 || time <= Keys[0].Time) return Keys[0].Value;
        if (time >= Keys[n - 1].Time) return Keys[n - 1].Value;
        int i = 0;
        while (i < n - 2 && Keys[i + 1].Time <= time) i++;
        var k0 = Keys[i]; var k1 = Keys[i + 1];
        float dt = k1.Time - k0.Time;
        if (dt < 1e-6f) return k1.Value;
        if (k0.Interpolation == KeyInterpolation.Constant) return k0.Value;
        float t = (time - k0.Time) / dt;
        if (k0.Interpolation == KeyInterpolation.Linear) return k0.Value + (k1.Value - k0.Value) * t;
        float t2 = t * t, t3 = t2 * t;
        float h00 = 2 * t3 - 3 * t2 + 1, h10 = t3 - 2 * t2 + t, h01 = -2 * t3 + 3 * t2, h11 = t3 - t2;
        return h00 * k0.Value + h10 * dt * k0.OutTangent + h01 * k1.Value + h11 * dt * k1.InTangent;
    }

    /// <summary>Evaluate derivative (value per second) at time, used by the curve editor to draw tangents.</summary>
    public float EvaluateDerivative(float time)
    {
        int n = Keys.Count;
        if (n < 2) return 0f;
        if (time <= Keys[0].Time) return Keys[0].OutTangent;
        if (time >= Keys[n - 1].Time) return Keys[n - 1].InTangent;
        int i = 0;
        while (i < n - 2 && Keys[i + 1].Time <= time) i++;
        var k0 = Keys[i]; var k1 = Keys[i + 1];
        float dt = k1.Time - k0.Time; if (dt < 1e-6f) return 0;
        float t = (time - k0.Time) / dt;
        if (k0.Interpolation == KeyInterpolation.Constant) return 0f;
        if (k0.Interpolation == KeyInterpolation.Linear) return (k1.Value - k0.Value) / dt;
        float t2 = t * t, t3 = t2 * t;
        float h00 = 2 * t3 - 3 * t2 + 1, h10 = t3 - 2 * t2 + t, h01 = -2 * t3 + 3 * t2, h11 = t3 - t2;
        float d00 = 6 * t2 - 6 * t, d10 = 3 * t2 - 4 * t + 1, d01 = -6 * t2 + 6 * t, d11 = 3 * t2 - 2 * t;
        return (d00 * k0.Value + d01 * k1.Value) / dt + d10 * k0.OutTangent + d11 * k1.InTangent;
    }

    public AnimationCurve Clone() { var c = new AnimationCurve(); c.Keys.AddRange(Keys); return c; }
}

public enum AnimatedProperty
{
    LocalPositionX = 0, LocalPositionY = 1, LocalPositionZ = 2,
    LocalEulerX = 3, LocalEulerY = 4, LocalEulerZ = 5,
    LocalScaleX = 6, LocalScaleY = 7, LocalScaleZ = 8,
}

public static class AnimatedPropertyInfo
{
    public static string DisplayName(AnimatedProperty p) => p switch
    {
        AnimatedProperty.LocalPositionX => "localPosition.x", AnimatedProperty.LocalPositionY => "localPosition.y", AnimatedProperty.LocalPositionZ => "localPosition.z",
        AnimatedProperty.LocalEulerX => "localEulerAngles.x", AnimatedProperty.LocalEulerY => "localEulerAngles.y", AnimatedProperty.LocalEulerZ => "localEulerAngles.z",
        AnimatedProperty.LocalScaleX => "localScale.x", AnimatedProperty.LocalScaleY => "localScale.y", AnimatedProperty.LocalScaleZ => "localScale.z", _ => p.ToString()
    };
    public static Color CurveColor(AnimatedProperty p)
    {
        switch ((int)p % 3) { case 0: return Color.Hex(0xE0605A); case 1: return Color.Hex(0x6FCF6F); default: return Color.Hex(0x5B9BD5); }
    }
}

public sealed class AnimationBinding
{
    public string Path = "";
    public AnimatedProperty Property;
    public AnimationCurve Curve = new();
}

/// <summary>Property of a skeleton bone driven by a <see cref="SkeletonTrack"/>.</summary>
public enum SkeletonTrackTarget { Translation = 0, Rotation = 1, Scale = 2 }

/// <summary>Keyframe interpolation of an imported skeletal track.</summary>
public enum SkeletonInterpolation { Linear = 0, Step = 1, CubicSpline = 2 }

/// <summary>
/// Imported skeletal animation channel targeting a bone path (relative to the model's "Skeleton" root).
/// Translation/scale values are stored in xyz, rotation values as quaternions (xyzw).
/// </summary>
public sealed class SkeletonTrack
{
    public string Path = "";
    public SkeletonTrackTarget Target = SkeletonTrackTarget.Translation;
    public SkeletonInterpolation Interpolation = SkeletonInterpolation.Linear;
    public readonly List<float> Times = new();
    public readonly List<Vector4> Values = new();
    /// <summary>Cubic spline in-tangents (same key count as <see cref="Values"/>); null for linear/step tracks.</summary>
    public List<Vector4> InTangents;
    /// <summary>Cubic spline out-tangents; null for linear/step tracks.</summary>
    public List<Vector4> OutTangents;

    public float Length => Times.Count > 0 ? Times[^1] : 0f;
    public int KeyCount => Times.Count;

    static Vector4 Hermite(Vector4 v0, Vector4 outTan, Vector4 v1, Vector4 inTan, float dt, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        float h00 = 2 * t3 - 3 * t2 + 1, h10 = t3 - 2 * t2 + t, h01 = -2 * t3 + 3 * t2, h11 = t3 - t2;
        return v0 * h00 + outTan * (dt * h10) + v1 * h01 + inTan * (dt * h11);
    }

    bool Segment(float time, out int i0, out int i1, out float t, out bool step)
    {
        i0 = 0; i1 = 0; t = 0f; step = false;
        int n = Times.Count;
        if (n == 0 || Values.Count == 0) return false;
        if (n == 1 || time <= Times[0]) { i0 = i1 = 0; return true; }
        if (time >= Times[n - 1]) { i0 = i1 = n - 1; return true; }
        int lo = 0, hi = n - 1;
        while (hi - lo > 1) { int mid = (lo + hi) >> 1; if (Times[mid] <= time) lo = mid; else hi = mid; }
        i0 = lo; i1 = hi;
        float dt = Times[i1] - Times[i0];
        t = dt > 1e-7f ? (time - Times[i0]) / dt : 0f;
        step = Interpolation == SkeletonInterpolation.Step;
        return true;
    }

    /// <summary>Samples a translation/scale channel at <paramref name="time"/>.</summary>
    public Vector3 EvaluateVector(float time)
    {
        if (!Segment(time, out int i0, out int i1, out float t, out bool step)) return Vector3.zero;
        Vector4 v0 = Values[Math.Min(i0, Values.Count - 1)];
        if (i0 == i1) return new Vector3(v0.x, v0.y, v0.z);
        Vector4 v1 = Values[Math.Min(i1, Values.Count - 1)];
        if (step) return new Vector3(v0.x, v0.y, v0.z);
        float dt = Times[i1] - Times[i0];
        Vector4 r;
        if (Interpolation == SkeletonInterpolation.CubicSpline && OutTangents != null && InTangents != null && i1 < InTangents.Count && i0 < OutTangents.Count)
            r = Hermite(v0, OutTangents[i0], v1, InTangents[i1], dt, t);
        else r = v0 + (v1 - v0) * t;
        return new Vector3(r.x, r.y, r.z);
    }

    /// <summary>Samples a rotation channel (slerp / cubic hermite for glTF quaternions).</summary>
    public Quaternion EvaluateRotation(float time)
    {
        if (!Segment(time, out int i0, out int i1, out float t, out bool step)) return Quaternion.identity;
        Vector4 v0 = Values[Math.Min(i0, Values.Count - 1)];
        var q0 = new Quaternion(v0.x, v0.y, v0.z, v0.w).normalized;
        if (i0 == i1 || step) return q0;
        Vector4 v1 = Values[Math.Min(i1, Values.Count - 1)];
        var q1 = new Quaternion(v1.x, v1.y, v1.z, v1.w).normalized;
        if (Interpolation == SkeletonInterpolation.CubicSpline && OutTangents != null && InTangents != null && i1 < InTangents.Count && i0 < OutTangents.Count)
        {
            float dt = Times[i1] - Times[i0];
            var r = Hermite(v0, OutTangents[i0], v1, InTangents[i1], dt, t);
            return new Quaternion(r.x, r.y, r.z, r.w).normalized;
        }
        return Quaternion.Slerp(q0, q1, t);
    }

    public SkeletonTrack Clone()
    {
        var s = new SkeletonTrack { Path = Path, Target = Target, Interpolation = Interpolation };
        s.Times.AddRange(Times); s.Values.AddRange(Values);
        if (InTangents != null) s.InTangents = new List<Vector4>(InTangents);
        if (OutTangents != null) s.OutTangents = new List<Vector4>(OutTangents);
        return s;
    }

    static JsonArray Vec4Array(Vector4 v) => new(v.x, v.y, v.z, v.w);
    static Vector4 ReadVec4(JsonNode n)
    {
        var a = n.AsArray();
        return new Vector4((float)a[0], (float)a[1], (float)a[2], a.Count > 3 ? (float)a[3] : 0f);
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["path"] = Path,
            ["target"] = Target == SkeletonTrackTarget.Rotation ? "rotation" : Target == SkeletonTrackTarget.Scale ? "scale" : "translation",
            ["interp"] = Interpolation == SkeletonInterpolation.Step ? "step" : Interpolation == SkeletonInterpolation.CubicSpline ? "cubic" : "linear",
        };
        var times = new JsonArray();
        for (int i = 0; i < Times.Count; i++) times.Add(Times[i]);
        o["times"] = times;
        var vals = new JsonArray();
        foreach (var v in Values) vals.Add(Vec4Array(v));
        o["values"] = vals;
        if (InTangents != null)
        {
            var tin = new JsonArray(); foreach (var v in InTangents) tin.Add(Vec4Array(v)); o["inTangents"] = tin;
        }
        if (OutTangents != null)
        {
            var tout = new JsonArray(); foreach (var v in OutTangents) tout.Add(Vec4Array(v)); o["outTangents"] = tout;
        }
        return o;
    }

    public static SkeletonTrack FromJson(JsonObject o)
    {
        var s = new SkeletonTrack();
        if (o == null) return s;
        s.Path = (string)o["path"] ?? "";
        string target = (string)o["target"] ?? "translation";
        s.Target = target == "rotation" ? SkeletonTrackTarget.Rotation : target == "scale" ? SkeletonTrackTarget.Scale : SkeletonTrackTarget.Translation;
        string interp = (string)o["interp"] ?? "linear";
        s.Interpolation = interp == "step" ? SkeletonInterpolation.Step : interp == "cubic" ? SkeletonInterpolation.CubicSpline : SkeletonInterpolation.Linear;
        if (o["times"] is JsonArray ta) foreach (var tn in ta) s.Times.Add(tn != null ? (float)tn : 0f);
        if (o["values"] is JsonArray va) foreach (var vn in va) if (vn is JsonArray) s.Values.Add(ReadVec4(vn));
        if (o["inTangents"] is JsonArray ia) { s.InTangents = new List<Vector4>(); foreach (var vn in ia) if (vn is JsonArray) s.InTangents.Add(ReadVec4(vn)); }
        if (o["outTangents"] is JsonArray oa) { s.OutTangents = new List<Vector4>(); foreach (var vn in oa) if (vn is JsonArray) s.OutTangents.Add(ReadVec4(vn)); }
        return s;
    }
}

/// <summary>Animation event frame: invokes a named callback when clip playback crosses Time (seconds).</summary>
public sealed class AnimationClipEvent
{
    public float Time = 0f;
    public string Name = "";
    public AnimationClipEvent() { }
    public AnimationClipEvent(float time, string name) { Time = time; Name = name ?? ""; }
}

/// <summary>Animation curve driving a morph target (blend shape) weight over time (glTF "weights" channels).</summary>
public sealed class MorphTrack
{
    public string Target = "";
    public readonly List<float> Times = new();
    public readonly List<float> Values = new();
    public float Length => Times.Count > 0 ? Times[^1] : 0f;

    public float Evaluate(float time)
    {
        int n = Math.Min(Times.Count, Values.Count);
        if (n == 0) return 0f;
        if (n == 1 || time <= Times[0]) return Values[0];
        if (time >= Times[n - 1]) return Values[n - 1];
        int lo = 0;
        for (int i = 1; i < n; i++) if (Times[i] >= time) { lo = i - 1; break; }
        float dt = Times[lo + 1] - Times[lo];
        float a = dt > 1e-6f ? (time - Times[lo]) / dt : 0f;
        return Values[lo] + (Values[lo + 1] - Values[lo]) * a;
    }

    public MorphTrack Clone()
    {
        var t = new MorphTrack { Target = Target };
        t.Times.AddRange(Times); t.Values.AddRange(Values);
        return t;
    }
}

public sealed class AnimationClipData
{
    public string Name = "New Animation";
    public float SampleRate = 60f;
    public bool Loop = true;
    public readonly List<AnimationBinding> Bindings = new();
    /// <summary>Imported skeletal animation channels (glTF skin/bone animations). Empty for transform-curve clips authored in the editor.</summary>
    public readonly List<SkeletonTrack> SkeletonTracks = new();
    /// <summary>Event frames fired by the runtime when playback crosses their time (footsteps, hit frames, ...).</summary>
    public readonly List<AnimationClipEvent> Events = new();
    /// <summary>Morph target (blend shape) weight curves sampled by the runtime into SkinnedMeshRenderer.MorphWeights.</summary>
    public readonly List<MorphTrack> MorphTracks = new();
    public bool HasSkeletonTracks => SkeletonTracks.Count > 0;
    public bool HasMorphTracks => MorphTracks.Count > 0;

    public float Length
    {
        get
        {
            float max = HasSkeletonTracks ? 0.02f : 0.5f;
            foreach (var b in Bindings) if (b.Curve.Keys.Count > 0) max = MathF.Max(max, b.Curve.Keys[^1].Time);
            foreach (var t in SkeletonTracks) if (t.Times.Count > 0) max = MathF.Max(max, t.Times[^1]);
            foreach (var m in MorphTracks) if (m.Times.Count > 0) max = MathF.Max(max, m.Times[^1]);
            return max;
        }
    }

    public AnimationBinding GetOrAddBinding(string path, AnimatedProperty prop)
    {
        foreach (var b in Bindings) if (b.Path == path && b.Property == prop) return b;
        var nb = new AnimationBinding { Path = path, Property = prop };
        Bindings.Add(nb);
        return nb;
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["name"] = Name, ["sampleRate"] = SampleRate, ["loop"] = Loop };
        var arr = new JsonArray();
        foreach (var b in Bindings)
        {
            var bo = new JsonObject { ["path"] = b.Path, ["property"] = (int)b.Property };
            var keys = new JsonArray();
            foreach (var k in b.Curve.Keys)
                keys.Add(new JsonObject { ["t"] = k.Time, ["v"] = k.Value, ["in"] = k.InTangent, ["out"] = k.OutTangent, ["i"] = (int)k.Interpolation });
            bo["keys"] = keys;
            arr.Add(bo);
        }
        o["bindings"] = arr;
        if (SkeletonTracks.Count > 0)
        {
            var ta = new JsonArray();
            foreach (var t in SkeletonTracks) ta.Add(t.ToJson());
            o["skeletonTracks"] = ta;
        }
        if (Events.Count > 0)
        {
            var ea = new JsonArray();
            foreach (var ev in Events) ea.Add(new JsonObject { ["t"] = ev.Time, ["name"] = ev.Name ?? "" });
            o["events"] = ea;
        }
        if (MorphTracks.Count > 0)
        {
            var ma = new JsonArray();
            foreach (var m in MorphTracks)
            {
                var ta = new JsonArray(); foreach (var x in m.Times) ta.Add(x);
                var va = new JsonArray(); foreach (var x in m.Values) va.Add(x);
                ma.Add(new JsonObject { ["target"] = m.Target ?? "", ["times"] = ta, ["values"] = va });
            }
            o["morphTracks"] = ma;
        }
        return o;
    }

    public static AnimationClipData FromJson(JsonObject o)
    {
        var c = new AnimationClipData();
        if (o == null) return c;
        c.Name = (string)o["name"] ?? c.Name;
        if (o["sampleRate"] != null) c.SampleRate = (float)o["sampleRate"];
        if (o["loop"] != null) c.Loop = (bool)o["loop"];
        if (o["bindings"] is JsonArray arr)
        {
            foreach (var bn in arr)
            {
                if (bn is not JsonObject bo) continue;
                var b = new AnimationBinding { Path = (string)bo["path"] ?? "", Property = (AnimatedProperty)(int)bo["property"] };
                if (bo["keys"] is JsonArray keys)
                {
                    foreach (var kn in keys)
                    {
                        if (kn is not JsonObject ko) continue;
                        b.Curve.Keys.Add(new Keyframe((float)ko["t"], (float)ko["v"], ko["in"] != null ? (float)ko["in"] : 0f, ko["out"] != null ? (float)ko["out"] : 0f, ko["i"] != null ? (KeyInterpolation)(int)ko["i"] : KeyInterpolation.Smooth));
                    }
                }
                c.Bindings.Add(b);
            }
        }
        if (o["skeletonTracks"] is JsonArray tracks)
            foreach (var tn in tracks) if (tn is JsonObject to) c.SkeletonTracks.Add(SkeletonTrack.FromJson(to));
        if (o["events"] is JsonArray events)
            foreach (var en in events) if (en is JsonObject eo) c.Events.Add(new AnimationClipEvent(eo["t"] != null ? (float)eo["t"] : 0f, (string)eo["name"] ?? ""));
        if (o["morphTracks"] is JsonArray morphs)
            foreach (var mn in morphs)
            {
                if (mn is not JsonObject mo) continue;
                var mt = new MorphTrack { Target = (string)mo["target"] ?? "" };
                if (mo["times"] is JsonArray ta) foreach (var x in ta) mt.Times.Add((float)x);
                if (mo["values"] is JsonArray va) foreach (var x in va) mt.Values.Add((float)x);
                c.MorphTracks.Add(mt);
            }
        return c;
    }

    public AnimationClipData Clone()
    {
        var c = new AnimationClipData { Name = Name, SampleRate = SampleRate, Loop = Loop };
        foreach (var b in Bindings) c.Bindings.Add(new AnimationBinding { Path = b.Path, Property = b.Property, Curve = b.Curve.Clone() });
        foreach (var t in SkeletonTracks) c.SkeletonTracks.Add(t.Clone());
        foreach (var ev in Events) c.Events.Add(new AnimationClipEvent(ev.Time, ev.Name));
        foreach (var m in MorphTracks) c.MorphTracks.Add(m.Clone());
        return c;
    }
}
