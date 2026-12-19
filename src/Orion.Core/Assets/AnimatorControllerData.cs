using System.Text.Json.Nodes;

namespace Orion;

public enum ControllerParameterType { Float = 0, Int = 1, Bool = 2, Trigger = 3 }

public sealed class ControllerParameter
{
    public string Name = "Param";
    public ControllerParameterType Type = ControllerParameterType.Float;
    /// <summary>Default numeric value (Float / Int); Bool and Trigger use 0/1.</summary>
    public float DefaultValue = 0f;

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["type"] = Type switch { ControllerParameterType.Int => "int", ControllerParameterType.Bool => "bool", ControllerParameterType.Trigger => "trigger", _ => "float" },
        ["default"] = DefaultValue,
    };

    public static ControllerParameter FromJson(JsonObject o)
    {
        var p = new ControllerParameter();
        if (o == null) return p;
        p.Name = (string)o["name"] ?? p.Name;
        string t = (string)o["type"] ?? "float";
        p.Type = t == "int" ? ControllerParameterType.Int : t == "bool" ? ControllerParameterType.Bool : t == "trigger" ? ControllerParameterType.Trigger : ControllerParameterType.Float;
        if (o["default"] != null) p.DefaultValue = (float)o["default"];
        return p;
    }
}

public enum ControllerMotionType { Clip = 0, BlendTree1D = 1, BlendTree2D = 2 }

/// <summary>One child clip of a blend tree: Threshold is used by 1D trees, X/Y position by 2D trees.</summary>
public sealed class ControllerMotionClip
{
    public string ClipGuid = "";
    public float Threshold = 0f;
    public float X = 0f, Y = 0f;

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["clipGuid"] = ClipGuid };
        if (Threshold != 0f) o["threshold"] = Threshold;
        if (X != 0f) o["x"] = X;
        if (Y != 0f) o["y"] = Y;
        return o;
    }

    public static ControllerMotionClip FromJson(JsonObject o)
    {
        var c = new ControllerMotionClip();
        if (o == null) return c;
        c.ClipGuid = (string)o["clipGuid"] ?? "";
        if (o["threshold"] != null) c.Threshold = (float)o["threshold"];
        if (o["x"] != null) c.X = (float)o["x"];
        if (o["y"] != null) c.Y = (float)o["y"];
        return c;
    }
}

/// <summary>State motion: a single clip, a 1D threshold blend tree or a 2D directional (inverse-distance) blend tree.</summary>
public sealed class ControllerMotion
{
    public ControllerMotionType Type = ControllerMotionType.Clip;
    public string ClipGuid = "";
    /// <summary>Blend parameter name; for 2D trees this is the X axis parameter.</summary>
    public string Parameter = "";
    /// <summary>Y axis parameter of a 2D blend tree.</summary>
    public string ParameterY = "";
    public readonly List<ControllerMotionClip> BlendClips = new();

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["type"] = Type switch { ControllerMotionType.BlendTree1D => "blend1d", ControllerMotionType.BlendTree2D => "blend2d", _ => "clip" } };
        if (Type == ControllerMotionType.Clip) o["clipGuid"] = ClipGuid;
        else
        {
            o["parameter"] = Parameter ?? "";
            if (Type == ControllerMotionType.BlendTree2D) o["parameterY"] = ParameterY ?? "";
            var arr = new JsonArray();
            foreach (var c in BlendClips) arr.Add(c.ToJson());
            o["clips"] = arr;
        }
        return o;
    }

    public static ControllerMotion FromJson(JsonObject o)
    {
        var m = new ControllerMotion();
        if (o == null) return m;
        string t = (string)o["type"] ?? "clip";
        if (t == "blend1d") m.Type = ControllerMotionType.BlendTree1D;
        else if (t == "blend2d") m.Type = ControllerMotionType.BlendTree2D;
        else m.Type = ControllerMotionType.Clip;
        m.ClipGuid = (string)o["clipGuid"] ?? "";
        m.Parameter = (string)o["parameter"] ?? "";
        m.ParameterY = (string)o["parameterY"] ?? "";
        if (o["clips"] is JsonArray arr) foreach (var cn in arr) if (cn is JsonObject co) m.BlendClips.Add(ControllerMotionClip.FromJson(co));
        return m;
    }
}

public sealed class ControllerState
{
    public string Name = "State";
    public ControllerMotion Motion = new();
    public float Speed = 1f;
    public bool Loop = true;
    /// <summary>Editor graph position of the state node.</summary>
    public float X = 80f, Y = 60f;

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["motion"] = Motion.ToJson(),
        ["speed"] = Speed,
        ["loop"] = Loop,
        ["x"] = X,
        ["y"] = Y,
    };

    public static ControllerState FromJson(JsonObject o)
    {
        var s = new ControllerState();
        if (o == null) return s;
        s.Name = (string)o["name"] ?? s.Name;
        if (o["motion"] is JsonObject mo) s.Motion = ControllerMotion.FromJson(mo);
        if (o["speed"] != null) s.Speed = (float)o["speed"];
        if (o["loop"] != null) s.Loop = (bool)o["loop"];
        if (o["x"] != null) s.X = (float)o["x"];
        if (o["y"] != null) s.Y = (float)o["y"];
        return s;
    }
}

public enum ControllerConditionMode { If = 0, IfNot = 1, Greater = 2, Less = 3, Equals = 4, NotEqual = 5 }

public sealed class ControllerCondition
{
    public string Parameter = "";
    public ControllerConditionMode Mode = ControllerConditionMode.If;
    public float Threshold = 0f;

    public JsonObject ToJson() => new()
    {
        ["param"] = Parameter,
        ["mode"] = Mode switch
        {
            ControllerConditionMode.IfNot => "ifnot", ControllerConditionMode.Greater => "greater", ControllerConditionMode.Less => "less",
            ControllerConditionMode.Equals => "equals", ControllerConditionMode.NotEqual => "notequal", _ => "if",
        },
        ["threshold"] = Threshold,
    };

    public static ControllerCondition FromJson(JsonObject o)
    {
        var c = new ControllerCondition();
        if (o == null) return c;
        c.Parameter = (string)o["param"] ?? "";
        string m = (string)o["mode"] ?? "if";
        c.Mode = m switch
        {
            "ifnot" => ControllerConditionMode.IfNot, "greater" => ControllerConditionMode.Greater, "less" => ControllerConditionMode.Less,
            "equals" => ControllerConditionMode.Equals, "notequal" => ControllerConditionMode.NotEqual, _ => ControllerConditionMode.If,
        };
        if (o["threshold"] != null) c.Threshold = (float)o["threshold"];
        return c;
    }
}

public sealed class ControllerTransition
{
    /// <summary>Special FromState value selecting an "Any State" transition.</summary>
    public const string AnyState = "*";
    public string FromState = "";
    public string ToState = "";
    public readonly List<ControllerCondition> Conditions = new();
    public bool HasExitTime = false;
    /// <summary>Normalized time (0..1) the current state must reach before this transition can fire.</summary>
    public float ExitTime = 1f;
    /// <summary>Crossfade duration in seconds (0 = instant).</summary>
    public float Duration = 0.15f;
    /// <summary>Allows Any State transitions to interrupt/restart the same state (or self-transitions on entered states).</summary>
    public bool CanTransitionToSelf = false;

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["from"] = FromState, ["to"] = ToState, ["duration"] = Duration };
        if (HasExitTime) { o["hasExitTime"] = true; o["exitTime"] = ExitTime; }
        if (CanTransitionToSelf) o["canTransitionToSelf"] = true;
        if (Conditions.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var c in Conditions) arr.Add(c.ToJson());
            o["conditions"] = arr;
        }
        return o;
    }

    public static ControllerTransition FromJson(JsonObject o)
    {
        var t = new ControllerTransition();
        if (o == null) return t;
        t.FromState = (string)o["from"] ?? "";
        t.ToState = (string)o["to"] ?? "";
        if (o["duration"] != null) t.Duration = (float)o["duration"];
        t.HasExitTime = (bool?)o["hasExitTime"] ?? false;
        if (o["exitTime"] != null) t.ExitTime = (float)o["exitTime"];
        t.CanTransitionToSelf = (bool?)o["canTransitionToSelf"] ?? false;
        if (o["conditions"] is JsonArray arr) foreach (var cn in arr) if (cn is JsonObject co) t.Conditions.Add(ControllerCondition.FromJson(co));
        return t;
    }
}

public enum ControllerLayerMode
{
    /// <summary>Blend the layer pose over the base pose (lerp / slerp).</summary>
    Override = 0,
    /// <summary>Treat the layer pose as a delta relative to the rest pose and add it on top of the base pose.</summary>
    Additive = 1,
}

/// <summary>
/// Additional layer of an Animator Controller: its own state machine evaluated after the base layer and blended over
/// it with <see cref="Weight"/> restricted to an avatar mask (<see cref="Mask"/> = subtree root joint paths relative to
/// the Skeleton; empty means the whole skeleton). Parameters are shared with the controller. Additive layers add the
/// pose difference relative to the skeleton rest pose; SyncPhase slaves the layer's normalized state phase to the base
/// layer's phase (useful for layered locomotion / upper-body overrides).
/// </summary>
public sealed class ControllerLayer
{
    public string Name = "Layer";
    public float Weight = 1f;
    public ControllerLayerMode Mode = ControllerLayerMode.Override;
    public bool SyncPhase = false;
    public readonly List<string> Mask = new();
    public readonly List<ControllerState> States = new();
    public readonly List<ControllerTransition> Transitions = new();
    public string DefaultState = "";

    public int FindState(string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < States.Count; i++) if (States[i].Name == name) return i;
        return -1;
    }

    public string UniqueStateName(string baseName = "New State")
    {
        string name = baseName; int n = 1;
        while (FindState(name) >= 0) name = baseName + " " + (++n);
        return name;
    }

    public ControllerState AddState(string baseName = "New State")
    {
        var s = new ControllerState { Name = UniqueStateName(baseName) };
        int i = States.Count;
        s.X = 36f + (i % 3) * 140f; s.Y = 24f + (i / 3) * 72f;
        States.Add(s);
        if (string.IsNullOrEmpty(DefaultState)) DefaultState = s.Name;
        return s;
    }

    public bool RemoveState(string name)
    {
        int i = FindState(name);
        if (i < 0) return false;
        States.RemoveAt(i);
        Transitions.RemoveAll(t => t.FromState == name || t.ToState == name);
        if (DefaultState == name) DefaultState = States.Count > 0 ? States[0].Name : "";
        return true;
    }

    public bool RenameState(string oldName, string newName)
    {
        if (string.IsNullOrEmpty(newName) || oldName == newName) return oldName == newName;
        int i = FindState(oldName);
        if (i < 0 || FindState(newName) >= 0) return false;
        States[i].Name = newName;
        foreach (var t in Transitions)
        {
            if (t.FromState == oldName) t.FromState = newName;
            if (t.ToState == oldName) t.ToState = newName;
        }
        if (DefaultState == oldName) DefaultState = newName;
        return true;
    }

    public ControllerTransition AddTransition(string fromState, string toState)
    {
        var t = new ControllerTransition { FromState = fromState, ToState = toState };
        Transitions.Add(t);
        return t;
    }

    public void Normalize()
    {
        var seen = new HashSet<string>();
        foreach (var s in States)
        {
            if (string.IsNullOrEmpty(s.Name)) s.Name = "State";
            string baseName = s.Name; int n = 1;
            while (!seen.Add(s.Name)) s.Name = baseName + " " + (++n);
        }
        Transitions.RemoveAll(t => string.IsNullOrEmpty(t.ToState) || FindState(t.ToState) < 0 || (t.FromState != ControllerTransition.AnyState && FindState(t.FromState) < 0));
        if (FindState(DefaultState) < 0) DefaultState = States.Count > 0 ? States[0].Name : "";
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["name"] = Name, ["weight"] = Weight, ["defaultState"] = DefaultState ?? "" };
        if (Mode == ControllerLayerMode.Additive) o["mode"] = "additive";
        if (SyncPhase) o["syncPhase"] = true;
        var mask = new JsonArray();
        foreach (var m in Mask) mask.Add(m ?? "");
        o["mask"] = mask;
        var ss = new JsonArray();
        foreach (var s in States) ss.Add(s.ToJson());
        o["states"] = ss;
        var ts = new JsonArray();
        foreach (var t in Transitions) ts.Add(t.ToJson());
        o["transitions"] = ts;
        return o;
    }

    public static ControllerLayer FromJson(JsonObject o)
    {
        var l = new ControllerLayer();
        if (o == null) return l;
        l.Name = (string)o["name"] ?? l.Name;
        if (o["weight"] != null) l.Weight = (float)o["weight"];
        l.Mode = ((string)o["mode"] ?? "override") == "additive" ? ControllerLayerMode.Additive : ControllerLayerMode.Override;
        l.SyncPhase = (bool?)o["syncPhase"] ?? false;
        l.DefaultState = (string)o["defaultState"] ?? "";
        if (o["mask"] is JsonArray ma) foreach (var mn in ma) { var s = (string)mn; if (!string.IsNullOrEmpty(s)) l.Mask.Add(s); }
        if (o["states"] is JsonArray ss) foreach (var sn in ss) if (sn is JsonObject so) l.States.Add(ControllerState.FromJson(so));
        if (o["transitions"] is JsonArray ts) foreach (var tn in ts) if (tn is JsonObject to) l.Transitions.Add(ControllerTransition.FromJson(to));
        l.Normalize();
        return l;
    }
}

/// <summary>
/// Unity-style Animator Controller asset (JSON `.controller`): parameters, states with clip / blend tree motions,
/// transitions (conditions, exit time, crossfade duration), the default state name and optional override Layers with
/// avatar masks. The runtime counterpart is Orion.Animation.AnimatorControllerRuntime.
/// </summary>
public sealed class AnimatorControllerData
{
    public string Name = "New Animator Controller";
    public readonly List<ControllerParameter> Parameters = new();
    public readonly List<ControllerState> States = new();
    public readonly List<ControllerTransition> Transitions = new();
    public string DefaultState = "";
    /// <summary>Optional override layers evaluated after the base layer (States/Transitions/DefaultState).</summary>
    public readonly List<ControllerLayer> Layers = new();

    public int FindParameter(string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < Parameters.Count; i++) if (Parameters[i].Name == name) return i;
        return -1;
    }

    public int FindState(string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < States.Count; i++) if (States[i].Name == name) return i;
        return -1;
    }

    public string UniqueStateName(string baseName = "New State")
    {
        string name = baseName; int n = 1;
        while (FindState(name) >= 0) name = baseName + " " + (++n);
        return name;
    }

    public string UniqueParameterName(string baseName = "Param")
    {
        string name = baseName; int n = 1;
        while (FindParameter(name) >= 0) name = baseName + " " + (++n);
        return name;
    }

    public ControllerState AddState(string baseName = "New State")
    {
        var s = new ControllerState { Name = UniqueStateName(baseName) };
        int i = States.Count;
        s.X = 70f + (i % 3) * 170f;
        s.Y = 56f + (i / 3) * 104f;
        States.Add(s);
        if (string.IsNullOrEmpty(DefaultState)) DefaultState = s.Name;
        return s;
    }

    public bool RemoveState(string name)
    {
        int i = FindState(name);
        if (i < 0) return false;
        States.RemoveAt(i);
        Transitions.RemoveAll(t => t.FromState == name || t.ToState == name);
        if (DefaultState == name) DefaultState = States.Count > 0 ? States[0].Name : "";
        return true;
    }

    /// <summary>Renames a state and updates transitions / default state. Returns false when the new name is empty or taken.</summary>
    public bool RenameState(string oldName, string newName)
    {
        if (string.IsNullOrEmpty(newName) || oldName == newName) return oldName == newName;
        int i = FindState(oldName);
        if (i < 0 || FindState(newName) >= 0) return false;
        States[i].Name = newName;
        foreach (var t in Transitions)
        {
            if (t.FromState == oldName) t.FromState = newName;
            if (t.ToState == oldName) t.ToState = newName;
        }
        if (DefaultState == oldName) DefaultState = newName;
        return true;
    }

    public ControllerParameter AddParameter(ControllerParameterType type = ControllerParameterType.Float, string baseName = null)
    {
        string prefix = baseName ?? type switch { ControllerParameterType.Bool => "Bool", ControllerParameterType.Trigger => "Trigger", ControllerParameterType.Int => "Int", _ => "Float" };
        var p = new ControllerParameter { Name = UniqueParameterName(prefix), Type = type };
        Parameters.Add(p);
        return p;
    }

    public bool RemoveParameter(string name)
    {
        int i = FindParameter(name);
        if (i < 0) return false;
        Parameters.RemoveAt(i);
        foreach (var t in Transitions) t.Conditions.RemoveAll(c => c.Parameter == name);
        foreach (var s in States)
        {
            if (s.Motion.Parameter == name) s.Motion.Parameter = "";
            if (s.Motion.ParameterY == name) s.Motion.ParameterY = "";
        }
        return true;
    }

    public bool RenameParameter(string oldName, string newName)
    {
        if (string.IsNullOrEmpty(newName) || oldName == newName) return oldName == newName;
        int i = FindParameter(oldName);
        if (i < 0 || FindParameter(newName) >= 0) return false;
        Parameters[i].Name = newName;
        foreach (var t in Transitions) foreach (var c in t.Conditions) if (c.Parameter == oldName) c.Parameter = newName;
        foreach (var s in States)
        {
            if (s.Motion.Parameter == oldName) s.Motion.Parameter = newName;
            if (s.Motion.ParameterY == oldName) s.Motion.ParameterY = newName;
        }
        return true;
    }

    public ControllerTransition AddTransition(string fromState, string toState)
    {
        var t = new ControllerTransition { FromState = fromState, ToState = toState };
        Transitions.Add(t);
        return t;
    }

    /// <summary>Ensures the loaded data is internally consistent (unique names, valid default state, transitions point at existing states).</summary>
    public void Normalize()
    {
        var seenP = new HashSet<string>();
        foreach (var p in Parameters)
        {
            if (string.IsNullOrEmpty(p.Name)) p.Name = "Param";
            string baseName = p.Name; int n = 1;
            while (!seenP.Add(p.Name)) p.Name = baseName + " " + (++n);
        }
        var seenS = new HashSet<string>();
        foreach (var s in States)
        {
            if (string.IsNullOrEmpty(s.Name)) s.Name = "State";
            string baseName = s.Name; int n = 1;
            while (!seenS.Add(s.Name)) s.Name = baseName + " " + (++n);
        }
        Transitions.RemoveAll(t => string.IsNullOrEmpty(t.ToState) || FindState(t.ToState) < 0 || (t.FromState != ControllerTransition.AnyState && FindState(t.FromState) < 0));
        if (FindState(DefaultState) < 0) DefaultState = States.Count > 0 ? States[0].Name : "";
        var seenL = new HashSet<string>();
        foreach (var layer in Layers)
        {
            if (layer == null) continue;
            if (string.IsNullOrEmpty(layer.Name)) layer.Name = "Layer";
            string baseName = layer.Name; int n = 1;
            while (!seenL.Add(layer.Name)) layer.Name = baseName + " " + (++n);
            layer.Normalize();
        }
    }

    public string UniqueLayerName(string baseName = "Layer")
    {
        string name = baseName; int n = 1;
        while (Layers.Any(l => l != null && l.Name == name)) name = baseName + " " + (++n);
        return name;
    }

    public ControllerLayer AddLayer(string baseName = "Layer")
    {
        var l = new ControllerLayer { Name = UniqueLayerName(baseName), Weight = 0.8f };
        Layers.Add(l);
        return l;
    }

    public bool RemoveLayer(string name)
    {
        int i = Layers.FindIndex(l => l != null && l.Name == name);
        if (i < 0) return false;
        Layers.RemoveAt(i);
        return true;
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["name"] = Name, ["defaultState"] = DefaultState ?? "" };
        var ps = new JsonArray();
        foreach (var p in Parameters) ps.Add(p.ToJson());
        o["parameters"] = ps;
        var ss = new JsonArray();
        foreach (var s in States) ss.Add(s.ToJson());
        o["states"] = ss;
        var ts = new JsonArray();
        foreach (var t in Transitions) ts.Add(t.ToJson());
        o["transitions"] = ts;
        if (Layers.Count > 0)
        {
            var ls = new JsonArray();
            foreach (var l in Layers) if (l != null) ls.Add(l.ToJson());
            o["layers"] = ls;
        }
        return o;
    }

    public static AnimatorControllerData FromJson(JsonObject o)
    {
        var c = new AnimatorControllerData();
        if (o == null) return c;
        c.Name = (string)o["name"] ?? c.Name;
        c.DefaultState = (string)o["defaultState"] ?? "";
        if (o["parameters"] is JsonArray ps) foreach (var pn in ps) if (pn is JsonObject po) c.Parameters.Add(ControllerParameter.FromJson(po));
        if (o["states"] is JsonArray ss) foreach (var sn in ss) if (sn is JsonObject so) c.States.Add(ControllerState.FromJson(so));
        if (o["transitions"] is JsonArray ts) foreach (var tn in ts) if (tn is JsonObject to) c.Transitions.Add(ControllerTransition.FromJson(to));
        if (o["layers"] is JsonArray ls) foreach (var ln in ls) if (ln is JsonObject lo) c.Layers.Add(ControllerLayer.FromJson(lo));
        c.Normalize();
        return c;
    }
}
