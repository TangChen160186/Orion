using Orion.AnimationCore;
using CoreAnimation = Orion.AnimationCore.Animation;

namespace Orion.Animation;

/// <summary>
/// State machine runtime built on top of <see cref="Orion.AnimationCore"/> and a <see cref="SkeletalRig"/>.
/// Features: parameters (Float / Int / Bool / Trigger), states with single-clip / 1D threshold blend tree / 2D
/// inverse-distance blend tree motions, transitions with AND conditions / normalized Exit Time / crossfade duration,
/// Any State transitions with trigger consumption, normalized-phase crossfades, multiple override layers with avatar
/// masks (subtree joint paths), single-clip state event frames, root motion extraction and an IK post-process hook.
/// All pose buffers are preallocated; Update/Evaluate perform zero managed allocations when no event listeners allocate.
/// </summary>
public sealed class AnimatorControllerRuntime
{
    sealed class CompiledBlendClip
    {
        public CoreAnimation Animation;
        public string ClipGuid = "";
        public float Threshold, X, Y;
        public float Duration = 1f;
    }

    sealed class CompiledMotion
    {
        public ControllerMotionType Type;
        public ControllerMotion Source;
        public CoreAnimation Animation; // single clip motion
        public int ParamX = -1, ParamY = -1;
        public float Duration = 1f;
        public CompiledBlendClip[] Children = Array.Empty<CompiledBlendClip>();
    }

    sealed class CompiledState
    {
        public ControllerState Source;
        public string Name;
        public CompiledMotion Motion;
        public float Speed = 1f;
        public bool Loop = true;
    }

    sealed class LayerRuntime
    {
        public string Name;
        public ControllerLayer SourceLayer; // null for the base layer
        public CompiledState[] States = Array.Empty<CompiledState>();
        public Dictionary<string, int> StateIndex = new();
        public List<ControllerTransition> Transitions = new();
        public int Current = -1;
        public int Source = -1;
        public float CurrentNorm;
        public float SourceNorm;
        public float TransitionElapsed;
        public float TransitionDuration;
        public float Weight = 1f;
        public ControllerLayerMode Mode = ControllerLayerMode.Override;
        public bool SyncPhase;
        /// <summary>Per-joint 0/1 avatar mask; null means the whole skeleton.</summary>
        public float[] Mask;
        public LocalPose PoseCurrent, PoseSource, Output;
        public byte[] FlagsCurrent, FlagsSource, FlagsOutput;
        public LocalPose[] ScratchA, ScratchB;
        public float[] WeightsA, WeightsB, RawWeights;
    }

    public SkeletalRig Rig { get; }
    public AnimatorControllerData Controller { get; private set; }
    public float Speed = 1f;
    public bool Playing = true;
    public bool ApplyRootMotion;
    public LocalPose OutputPose => _output;
    /// <summary>Optional post-process hook (IK / constraints / procedural physics) run on the blended local pose just
    /// before it is written to bone transforms. The callback receives the update delta time (0 when paused) and may
    /// modify the pose; it must OR the channel bits it changes into the flags array.</summary>
    public Action<SkeletalRig, LocalPose, byte[], float> PostProcessPose;
    public event Action<string> AnimationEvent;
    public event Action<string, string> StateChanged;

    readonly Func<string, AnimationClipData> _clipResolver;
    readonly Dictionary<string, AnimationClipData> _eventClips = new();
    LayerRuntime[] _machines = Array.Empty<LayerRuntime>();
    ControllerParameter[] _params = Array.Empty<ControllerParameter>();
    readonly Dictionary<string, int> _paramIndex = new();
    float[] _values = Array.Empty<float>();
    bool[] _triggers = Array.Empty<bool>();

    int _jointCount;
    readonly LocalPose _output;
    readonly byte[] _flagsOutput, _writeFlags, _lastWrittenFlags;
    RootMotionState _rootMotion;
    float _lastDt = 1f / 60f;

    public AnimatorControllerRuntime(SkeletalRig rig, AnimatorControllerData controller, Func<string, AnimationClipData> clipResolver = null)
    {
        Rig = rig ?? throw new ArgumentNullException(nameof(rig));
        Controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _clipResolver = clipResolver ?? Assets.AssetDatabase.LoadClip;
        _jointCount = rig.JointCount;
        _output = new LocalPose(_jointCount);
        _flagsOutput = new byte[_jointCount];
        _writeFlags = new byte[_jointCount];
        _lastWrittenFlags = new byte[_jointCount];

        CompileParameters();

        int maxChildren = 1;
        var layers = new List<LayerRuntime>();
        if (Controller.States.Count > 0)
        {
            layers.Add(CompileLayer(null, Controller.States, Controller.Transitions, Controller.DefaultState, 1f, null, ref maxChildren));
            foreach (var cl in Controller.Layers)
            {
                if (cl == null || cl.States.Count == 0) continue;
                float[] mask = BuildMask(rig.Skeleton, cl.Mask);
                layers.Add(CompileLayer(cl, cl.States, cl.Transitions, cl.DefaultState, cl.Weight, mask, ref maxChildren));
            }
        }
        _machines = layers.ToArray();
        foreach (var L in _machines)
        {
            L.PoseCurrent = new LocalPose(_jointCount);
            L.PoseSource = new LocalPose(_jointCount);
            L.Output = new LocalPose(_jointCount);
            L.FlagsCurrent = new byte[_jointCount];
            L.FlagsSource = new byte[_jointCount];
            L.FlagsOutput = new byte[_jointCount];
            L.ScratchA = new LocalPose[maxChildren];
            L.ScratchB = new LocalPose[maxChildren];
            for (int i = 0; i < maxChildren; i++) { L.ScratchA[i] = new LocalPose(_jointCount); L.ScratchB[i] = new LocalPose(_jointCount); }
            L.WeightsA = new float[maxChildren];
            L.WeightsB = new float[maxChildren];
            L.RawWeights = new float[maxChildren];
            L.PoseCurrent.CopyFrom(rig.Skeleton.RestPose);
            L.PoseSource.CopyFrom(rig.Skeleton.RestPose);
            L.Output.CopyFrom(rig.Skeleton.RestPose);
        }
        _output.CopyFrom(rig.Skeleton.RestPose);
    }

    LayerRuntime BaseLayer => _machines.Length > 0 ? _machines[0] : null;

    // ------------------------------------------------------------------ setup
    void CompileParameters()
    {
        Controller.Normalize();
        _params = Controller.Parameters.ToArray();
        _values = new float[_params.Length];
        _triggers = new bool[_params.Length];
        _paramIndex.Clear();
        for (int i = 0; i < _params.Length; i++) _paramIndex[_params[i].Name] = i;
        for (int i = 0; i < _params.Length; i++)
        {
            _values[i] = _params[i].Type == ControllerParameterType.Bool ? (_params[i].DefaultValue != 0f ? 1f : 0f) : _params[i].Type == ControllerParameterType.Trigger ? 0f : _params[i].DefaultValue;
        }
    }

    LayerRuntime CompileLayer(ControllerLayer src, List<ControllerState> states, List<ControllerTransition> transitions, string defaultName, float weight, float[] mask, ref int maxChildren)
    {
        var compiled = new CompiledState[states.Count];
        var index = new Dictionary<string, int>();
        for (int si = 0; si < states.Count; si++)
        {
            var st = states[si];
            var cm = CompileMotion(st.Motion, ref maxChildren);
            compiled[si] = new CompiledState { Source = st, Name = st.Name, Motion = cm, Speed = st.Speed == 0f ? 1f : st.Speed, Loop = st.Loop };
            if (!index.ContainsKey(st.Name)) index[st.Name] = si;
        }
        int def = !string.IsNullOrEmpty(defaultName) && index.TryGetValue(defaultName, out int d) ? d : (states.Count > 0 ? 0 : -1);
        return new LayerRuntime
        {
            Name = src != null ? src.Name : "Base",
            SourceLayer = src,
            States = compiled,
            StateIndex = index,
            Transitions = transitions ?? new List<ControllerTransition>(),
            Current = def,
            Weight = weight,
            Mode = src != null ? src.Mode : ControllerLayerMode.Override,
            SyncPhase = src != null && src.SyncPhase,
            Mask = mask,
        };
    }

    CompiledMotion CompileMotion(ControllerMotion src, ref int maxChildren)
    {
        var m = new CompiledMotion { Type = src.Type, Source = src };
        if (src.Type == ControllerMotionType.Clip)
        {
            m.Animation = CompileClip(src.ClipGuid);
            m.Duration = m.Animation != null && m.Animation.Duration > 0.01f ? m.Animation.Duration : 0.01f;
            return m;
        }
        m.ParamX = _paramIndex.TryGetValue(src.Parameter ?? "", out int px) ? px : -1;
        m.ParamY = src.Type == ControllerMotionType.BlendTree2D && _paramIndex.TryGetValue(src.ParameterY ?? "", out int py) ? py : -1;
        var children = new List<CompiledBlendClip>();
        foreach (var bc in src.BlendClips)
        {
            var anim = CompileClip(bc.ClipGuid);
            if (anim == null) continue;
            float dur = anim.Duration > 0.01f ? anim.Duration : 0.01f;
            children.Add(new CompiledBlendClip { Animation = anim, ClipGuid = bc.ClipGuid, Threshold = bc.Threshold, X = bc.X, Y = bc.Y, Duration = dur });
            if (dur > m.Duration) m.Duration = dur;
        }
        if (src.Type == ControllerMotionType.BlendTree1D) children.Sort((a, b) => a.Threshold.CompareTo(b.Threshold));
        m.Children = children.ToArray();
        if (m.Children.Length == 0) m.Duration = 0.01f;
        if (m.Children.Length > maxChildren) maxChildren = m.Children.Length;
        return m;
    }

    CoreAnimation CompileClip(string clipGuid)
    {
        if (string.IsNullOrEmpty(clipGuid)) return null;
        AnimationClipData clip = null;
        try { clip = _clipResolver(clipGuid); } catch { }
        if (clip == null) return null;
        return Rig.GetOrCompile(clip, clipGuid);
    }

    static float[] BuildMask(Skeleton skeleton, IReadOnlyList<string> patterns)
    {
        if (patterns == null || patterns.Count == 0) return null;
        var entries = new List<string>();
        foreach (var p in patterns)
        {
            string e = (p ?? "").Trim();
            if (e.Length == 0) continue;
            if (e == "*") return null;
            if (e.StartsWith("Skeleton/")) e = e.Substring("Skeleton/".Length);
            e = e.TrimEnd('/');
            if (e.EndsWith("/*")) e = e.Substring(0, e.Length - 2);
            e = e.TrimEnd('*').TrimEnd('/');
            if (e.Length > 0) entries.Add(e);
        }
        if (entries.Count == 0) return null;
        int n = skeleton.JointCount;
        var mask = new float[n];
        for (int j = 0; j < n; j++)
        {
            string path = skeleton.GetJointPath(j);
            for (int e = 0; e < entries.Count; e++)
            {
                string en = entries[e];
                if (path == en || path.StartsWith(en + "/", StringComparison.Ordinal)) { mask[j] = 1f; break; }
            }
        }
        return mask;
    }

    // ------------------------------------------------------------------ parameters
    public bool HasParameter(string name) => _paramIndex.ContainsKey(name ?? "");
    public ControllerParameterType? GetParameterType(string name) => _paramIndex.TryGetValue(name ?? "", out int i) ? _params[i].Type : null;

    public void SetFloat(string name, float value)
    {
        if (!_paramIndex.TryGetValue(name ?? "", out int i)) return;
        if (_params[i].Type == ControllerParameterType.Trigger) return;
        _values[i] = _params[i].Type == ControllerParameterType.Int ? MathF.Round(value) : value;
    }
    public float GetFloat(string name) => _paramIndex.TryGetValue(name ?? "", out int i) ? _values[i] : 0f;

    public void SetInt(string name, int value)
    {
        if (!_paramIndex.TryGetValue(name ?? "", out int i)) return;
        if (_params[i].Type == ControllerParameterType.Trigger) return;
        _values[i] = value;
    }
    public int GetInt(string name) => _paramIndex.TryGetValue(name ?? "", out int i) ? (int)MathF.Round(_values[i]) : 0;

    public void SetBool(string name, bool value)
    {
        if (!_paramIndex.TryGetValue(name ?? "", out int i)) return;
        if (_params[i].Type == ControllerParameterType.Trigger) return;
        _values[i] = value ? 1f : 0f;
    }
    public bool GetBool(string name) => _paramIndex.TryGetValue(name ?? "", out int i) && _values[i] != 0f;

    public void SetTrigger(string name)
    {
        if (_paramIndex.TryGetValue(name ?? "", out int i) && _params[i].Type == ControllerParameterType.Trigger) _triggers[i] = true;
    }
    public void ResetTrigger(string name)
    {
        if (_paramIndex.TryGetValue(name ?? "", out int i)) _triggers[i] = false;
    }
    public bool GetTrigger(string name) => _paramIndex.TryGetValue(name ?? "", out int i) && _triggers[i];

    // ------------------------------------------------------------------ state queries (base layer + layers)
    public int LayerCount => _machines.Length;
    public string CurrentStateName => BaseLayer != null && BaseLayer.Current >= 0 ? BaseLayer.States[BaseLayer.Current].Name : "";
    public string PreviousStateName => BaseLayer != null && BaseLayer.Source >= 0 ? BaseLayer.States[BaseLayer.Source].Name : "";
    public bool IsInTransition => BaseLayer != null && BaseLayer.Source >= 0 && BaseLayer.TransitionDuration > 1e-5f;
    public float TransitionProgress => BaseLayer != null && BaseLayer.TransitionDuration > 1e-5f ? Mathf.Clamp01(BaseLayer.TransitionElapsed / BaseLayer.TransitionDuration) : 1f;
    public float NormalizedTime => BaseLayer != null ? BaseLayer.CurrentNorm : 0f;

    public string GetLayerName(int layerIndex) => layerIndex >= 0 && layerIndex < _machines.Length ? _machines[layerIndex].Name : "";
    public string GetLayerCurrentStateName(int layerIndex) => layerIndex >= 0 && layerIndex < _machines.Length && _machines[layerIndex].Current >= 0 ? _machines[layerIndex].States[_machines[layerIndex].Current].Name : "";
    public bool IsLayerInTransition(int layerIndex) => layerIndex >= 0 && layerIndex < _machines.Length && _machines[layerIndex].Source >= 0 && _machines[layerIndex].TransitionDuration > 1e-5f;
    public float GetLayerTransitionProgress(int layerIndex) => layerIndex >= 0 && layerIndex < _machines.Length && _machines[layerIndex].TransitionDuration > 1e-5f ? Mathf.Clamp01(_machines[layerIndex].TransitionElapsed / _machines[layerIndex].TransitionDuration) : 1f;
    public float GetLayerNormalizedTime(int layerIndex) => layerIndex >= 0 && layerIndex < _machines.Length ? _machines[layerIndex].CurrentNorm : 0f;

    /// <summary>Manual crossfade on the base layer (independent of transition conditions).</summary>
    public bool CrossFade(string stateName, float duration = 0.15f) => CrossFadeLayer(0, stateName, duration);

    public bool CrossFadeLayer(int layerIndex, string stateName, float duration = 0.15f)
    {
        if (layerIndex < 0 || layerIndex >= _machines.Length) return false;
        var L = _machines[layerIndex];
        if (!L.StateIndex.TryGetValue(stateName ?? "", out int idx)) return false;
        StartTransition(L, idx, MathF.Max(0f, duration));
        return true;
    }

    public bool Play(string stateName) => CrossFade(stateName, 0f);

    // ------------------------------------------------------------------ update
    public void Update(float dt, bool advance)
    {
        if (_machines.Length == 0) return;
        if (!Playing || !advance || dt <= 0f) { _lastDt = 0f; return; }
        _lastDt = Mathf.Clamp(dt, 0f, 0.05f);
        float step = dt * Speed;
        var baseL = _machines[0];
        for (int li = 0; li < _machines.Length; li++)
        {
            var L = _machines[li];
            if (L.Current < 0 || L.Current >= L.States.Length) continue;
            if (li > 0 && L.SyncPhase)
            {
                // Synced layers follow the base layer's normalized phase instead of advancing independently.
                float prev = L.CurrentNorm;
                float next = baseL != null ? baseL.CurrentNorm : L.CurrentNorm;
                FireStateEvents(L, L.Current, prev, next, next < prev - 1e-5f);
                L.CurrentNorm = next;
            }
            else AdvanceState(L, L.Current, ref L.CurrentNorm, step, true);
            if (L.Source >= 0)
            {
                AdvanceState(L, L.Source, ref L.SourceNorm, step, false);
                L.TransitionElapsed += step;
                if (L.TransitionElapsed >= L.TransitionDuration)
                {
                    L.TransitionElapsed = 0f;
                    L.TransitionDuration = 0f;
                    L.Source = -1;
                    L.SourceNorm = 0f;
                }
            }
            if (L.Source < 0) EvaluateTransitions(L);
        }
    }

    void AdvanceState(LayerRuntime L, int stateIdx, ref float norm, float dt, bool fireEvents)
    {
        var st = L.States[stateIdx];
        float dur = MathF.Max(0.01f, st.Motion.Duration);
        float delta = dt * st.Speed / dur;
        if (MathF.Abs(delta) < 1e-12f) return;
        float prev = norm;
        float next = prev + delta;
        bool wrapped = false;
        if (st.Loop)
        {
            if (next >= 1f || next < 0f) { next -= MathF.Floor(next); wrapped = true; }
        }
        else
        {
            if (next < 0f) next = 0f; else if (next > 1f) next = 1f;
        }
        if (fireEvents) FireStateEvents(L, stateIdx, prev, next, wrapped);
        norm = next;
    }

    void FireStateEvents(LayerRuntime L, int stateIdx, float prevNorm, float nextNorm, bool wrapped)
    {
        if (stateIdx < 0 || stateIdx >= L.States.Length) return;
        var st = L.States[stateIdx];
        string guid = DominantEventClipGuid(st.Motion);
        if (string.IsNullOrEmpty(guid)) return;
        var clip = ResolveEventClip(guid);
        if (clip == null) return;
        float dur = MathF.Max(0.01f, st.Motion.Duration);
        AnimationEventDispatch.FireNormalizedEvents(clip, dur, prevNorm, nextNorm, wrapped, FireEvent);
    }

    /// <summary>Returns the base layer's dominant current clip when it carries morph tracks, together with the clip
    /// time in seconds (state normalized phase times clip length). Used by the engine runtime to drive blend shapes.</summary>
    public AnimationClipData GetMorphClip(out float timeSeconds)
    {
        timeSeconds = 0f;
        var baseL = BaseLayer;
        if (baseL == null || baseL.Current < 0 || baseL.Current >= baseL.States.Length) return null;
        var motion = baseL.States[baseL.Current].Motion;
        if (motion == null) return null;
        string guid = DominantEventClipGuid(motion);
        if (string.IsNullOrEmpty(guid)) return null;
        var clip = ResolveEventClip(guid);
        if (clip == null || !clip.HasMorphTracks) return null;
        timeSeconds = Mathf.Clamp01(baseL.CurrentNorm) * MathF.Max(0.01f, clip.Length);
        return clip;
    }

    /// <summary>Event frames of a blend tree state come from its dominant child clip (weight &gt;= 0.5 for 1D, nearest child for 2D).</summary>
    string DominantEventClipGuid(CompiledMotion m)
    {
        if (m == null) return "";
        if (m.Type == ControllerMotionType.Clip) return m.Source?.ClipGuid ?? "";
        var c = m.Children;
        if (c.Length == 0) return "";
        if (c.Length == 1) return c[0].ClipGuid;
        if (m.Type == ControllerMotionType.BlendTree1D)
        {
            float x = m.ParamX >= 0 ? _values[m.ParamX] : 0f;
            if (x <= c[0].Threshold) return c[0].ClipGuid;
            if (x >= c[c.Length - 1].Threshold) return c[c.Length - 1].ClipGuid;
            for (int i = 0; i < c.Length - 1; i++)
            {
                if (x >= c[i].Threshold && x <= c[i + 1].Threshold)
                {
                    float span = c[i + 1].Threshold - c[i].Threshold;
                    float alpha = span > 1e-6f ? Mathf.Clamp01((x - c[i].Threshold) / span) : 0f;
                    return alpha >= 0.5f ? c[i + 1].ClipGuid : c[i].ClipGuid;
                }
            }
            return c[0].ClipGuid;
        }
        // 2D directional tree: dominant child is the nearest child (largest inverse-distance weight).
        float px = m.ParamX >= 0 ? _values[m.ParamX] : 0f;
        float py = m.ParamY >= 0 ? _values[m.ParamY] : 0f;
        int best = 0; float bestD = float.MaxValue;
        for (int i = 0; i < c.Length; i++)
        {
            float dx = c[i].X - px, dy = c[i].Y - py;
            float d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return c[best].ClipGuid;
    }

    AnimationClipData ResolveEventClip(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        if (_eventClips.TryGetValue(guid, out var clip)) return clip;
        try { clip = _clipResolver(guid); } catch { clip = null; }
        _eventClips[guid] = clip;
        return clip;
    }

    void FireEvent(string name) => AnimationEvent?.Invoke(name);

    void EvaluateTransitions(LayerRuntime L)
    {
        if (L.Current < 0 || L.Current >= L.States.Length) return;
        string curName = L.States[L.Current].Name;
        for (int i = 0; i < L.Transitions.Count; i++)
        {
            var t = L.Transitions[i];
            if (t.FromState != curName) continue;
            if (TryTakeTransition(L, t, false)) return;
        }
        for (int i = 0; i < L.Transitions.Count; i++)
        {
            var t = L.Transitions[i];
            if (t.FromState != ControllerTransition.AnyState) continue;
            if (t.ToState == curName && !t.CanTransitionToSelf) continue;
            if (TryTakeTransition(L, t, true)) return;
        }
    }

    bool TryTakeTransition(LayerRuntime L, ControllerTransition t, bool isAnyState)
    {
        if (!L.StateIndex.TryGetValue(t.ToState ?? "", out int toIdx)) return false;
        if (!isAnyState && t.HasExitTime && L.CurrentNorm + 1e-5f < Mathf.Clamp01(t.ExitTime)) return false;
        for (int i = 0; i < t.Conditions.Count; i++) if (!ConditionPasses(t.Conditions[i])) return false;

        for (int i = 0; i < t.Conditions.Count; i++)
        {
            var c = t.Conditions[i];
            if (_paramIndex.TryGetValue(c.Parameter ?? "", out int pi) && _params[pi].Type == ControllerParameterType.Trigger) _triggers[pi] = false;
        }
        StartTransition(L, toIdx, t.Duration);
        return true;
    }

    bool ConditionPasses(ControllerCondition c)
    {
        if (c == null || !_paramIndex.TryGetValue(c.Parameter ?? "", out int i)) return false;
        var type = _params[i].Type;
        float v = _values[i];
        bool trigger = _triggers[i];
        switch (c.Mode)
        {
            case ControllerConditionMode.If:
                return type == ControllerParameterType.Trigger ? trigger : type == ControllerParameterType.Bool ? v != 0f : v != 0f;
            case ControllerConditionMode.IfNot:
                return type == ControllerParameterType.Trigger ? !trigger : type == ControllerParameterType.Bool ? v == 0f : v == 0f;
            case ControllerConditionMode.Greater:
                return type != ControllerParameterType.Trigger && type != ControllerParameterType.Bool && v > c.Threshold;
            case ControllerConditionMode.Less:
                return type != ControllerParameterType.Trigger && type != ControllerParameterType.Bool && v < c.Threshold;
            case ControllerConditionMode.Equals:
                if (type == ControllerParameterType.Trigger) return false;
                if (type == ControllerParameterType.Bool) return (v != 0f) == (c.Threshold >= 0.5f);
                return type == ControllerParameterType.Int ? (int)MathF.Round(v) == (int)MathF.Round(c.Threshold) : MathF.Abs(v - c.Threshold) <= 1e-5f;
            case ControllerConditionMode.NotEqual:
                if (type == ControllerParameterType.Trigger) return false;
                if (type == ControllerParameterType.Bool) return (v != 0f) != (c.Threshold >= 0.5f);
                return type == ControllerParameterType.Int ? (int)MathF.Round(v) != (int)MathF.Round(c.Threshold) : MathF.Abs(v - c.Threshold) > 1e-5f;
        }
        return false;
    }

    void StartTransition(LayerRuntime L, int toIdx, float duration)
    {
        if (toIdx < 0 || toIdx >= L.States.Length) return;
        string fromName = L.Current >= 0 && L.Current < L.States.Length ? L.States[L.Current].Name : "";
        string toName = L.States[toIdx].Name;
        if (duration <= 1e-4f || L.Current < 0)
        {
            L.Source = -1;
            L.SourceNorm = 0f;
            L.TransitionElapsed = 0f;
            L.TransitionDuration = 0f;
            L.Current = toIdx;
            L.CurrentNorm = 0f;
        }
        else
        {
            L.Source = L.Current;
            L.SourceNorm = L.CurrentNorm;
            L.Current = toIdx;
            L.CurrentNorm = 0f;
            L.TransitionElapsed = 0f;
            L.TransitionDuration = duration;
        }
        StateChanged?.Invoke(fromName, toName);
    }

    // ------------------------------------------------------------------ evaluation
    public void Evaluate()
    {
        if (_machines.Length == 0) return;
        int n = _jointCount;
        var baseL = _machines[0];
        if (baseL.Current < 0 || baseL.Current >= baseL.States.Length) return;

        EvaluateLayer(baseL, n);
        _output.CopyFrom(baseL.Output);
        Array.Copy(baseL.FlagsOutput, _flagsOutput, n);

        for (int li = 1; li < _machines.Length; li++)
        {
            var L = _machines[li];
            if (L.Current < 0 || L.Current >= L.States.Length || L.Weight <= 0f) continue;
            EvaluateLayer(L, n);
            BlendLayerOverOutput(L, n);
        }

        RootMotion.Apply(Rig.Root, Rig.Skeleton, _output, ApplyRootMotion, ref _rootMotion);
        PostProcessPose?.Invoke(Rig, _output, _flagsOutput, _lastDt);

        // Channels written on the previous frame but no longer animated must be reset this frame (state / layer switches).
        for (int j = 0; j < n; j++) _writeFlags[j] = (byte)(_flagsOutput[j] | _lastWrittenFlags[j]);
        Rig.WriteMasked(_output, _writeFlags);
        Array.Copy(_flagsOutput, _lastWrittenFlags, n);
    }

    void EvaluateLayer(LayerRuntime L, int n)
    {
        L.PoseCurrent.CopyFrom(Rig.Skeleton.RestPose);
        Array.Clear(L.FlagsCurrent, 0, n);
        SampleMotion(L.States[L.Current], L.CurrentNorm, L.PoseCurrent, L.FlagsCurrent, L.ScratchA, L.WeightsA, L.RawWeights);

        if (L.Source >= 0 && L.TransitionDuration > 1e-5f)
        {
            L.PoseSource.CopyFrom(Rig.Skeleton.RestPose);
            Array.Clear(L.FlagsSource, 0, n);
            SampleMotion(L.States[L.Source], L.SourceNorm, L.PoseSource, L.FlagsSource, L.ScratchB, L.WeightsB, L.RawWeights);
            float alpha = Mathf.Clamp01(L.TransitionElapsed / L.TransitionDuration);
            L.Output.CopyFrom(L.PoseSource);
            PoseBlender.Blend(L.Output, L.PoseCurrent, alpha);
            for (int j = 0; j < n; j++) L.FlagsOutput[j] = (byte)(L.FlagsSource[j] | L.FlagsCurrent[j]);
        }
        else
        {
            L.Output.CopyFrom(L.PoseCurrent);
            Array.Copy(L.FlagsCurrent, L.FlagsOutput, n);
        }
    }

    void BlendLayerOverOutput(LayerRuntime L, int n)
    {
        float w = Mathf.Clamp01(L.Weight);
        if (w <= 0f) return;
        var src = L.Output;
        bool additive = L.Mode == ControllerLayerMode.Additive;
        var rest = Rig.Skeleton.RestPose;
        for (int j = 0; j < n; j++)
        {
            byte f = L.FlagsOutput[j];
            if (f == 0) continue;
            float mw = L.Mask == null ? w : w * L.Mask[j];
            if (mw <= 0f) continue;
            if (!additive)
            {
                if ((f & SkeletalRig.FlagTranslation) != 0)
                {
                    Vector3 a = _output.Translations[j], b = src.Translations[j];
                    _output.Translations[j] = new Vector3(a.x + (b.x - a.x) * mw, a.y + (b.y - a.y) * mw, a.z + (b.z - a.z) * mw);
                }
                if ((f & SkeletalRig.FlagRotation) != 0)
                    _output.Rotations[j] = mw >= 0.9999f ? src.Rotations[j] : Quaternion.Slerp(_output.Rotations[j], src.Rotations[j], mw);
                if ((f & SkeletalRig.FlagScale) != 0)
                {
                    Vector3 a = _output.Scales[j], b = src.Scales[j];
                    _output.Scales[j] = new Vector3(a.x + (b.x - a.x) * mw, a.y + (b.y - a.y) * mw, a.z + (b.z - a.z) * mw);
                }
            }
            else
            {
                // Additive layer: the layer pose is interpreted as a delta relative to the skeleton rest pose.
                if ((f & SkeletalRig.FlagTranslation) != 0)
                {
                    Vector3 d = src.Translations[j] - rest.Translations[j];
                    _output.Translations[j] = _output.Translations[j] + d * mw;
                }
                if ((f & SkeletalRig.FlagRotation) != 0)
                {
                    Quaternion delta = (rest.Rotations[j].Inverse() * src.Rotations[j]).normalized;
                    Quaternion scaled = mw >= 0.9999f ? delta : Quaternion.Slerp(Quaternion.identity, delta, mw);
                    _output.Rotations[j] = (_output.Rotations[j] * scaled).normalized;
                }
                if ((f & SkeletalRig.FlagScale) != 0)
                {
                    Vector3 rs = rest.Scales[j], ss = src.Scales[j], os = _output.Scales[j];
                    float rx = MathF.Abs(rs.x) > 1e-8f ? ss.x / rs.x : ss.x;
                    float ry = MathF.Abs(rs.y) > 1e-8f ? ss.y / rs.y : ss.y;
                    float rz = MathF.Abs(rs.z) > 1e-8f ? ss.z / rs.z : ss.z;
                    _output.Scales[j] = new Vector3(os.x * (1f + (rx - 1f) * mw), os.y * (1f + (ry - 1f) * mw), os.z * (1f + (rz - 1f) * mw));
                }
            }
            _flagsOutput[j] |= f;
        }
    }

    void SampleMotion(CompiledState st, float norm, LocalPose output, byte[] flags, LocalPose[] scratch, float[] weights, float[] rawWeights)
    {
        var m = st.Motion;
        float phase = Mathf.Clamp01(norm);
        if (m.Type == ControllerMotionType.Clip)
        {
            if (m.Animation == null) return;
            SamplingJob.Run(m.Animation, phase * m.Animation.Duration, output);
            Rig.AccumulateFlags(m.Animation, flags);
            return;
        }
        int count = m.Children.Length;
        if (count == 0) return;
        if (m.Type == ControllerMotionType.BlendTree1D) SampleBlend1D(m, phase, output, flags, scratch, weights);
        else SampleBlend2D(m, phase, output, flags, scratch, weights, rawWeights);
    }

    void SampleBlend1D(CompiledMotion m, float phase, LocalPose output, byte[] flags, LocalPose[] scratch, float[] weights)
    {
        var c = m.Children;
        int count = c.Length;
        float x = m.ParamX >= 0 ? _values[m.ParamX] : 0f;
        if (count == 1 || x <= c[0].Threshold) { SampleChild(c[0], phase, output, flags); return; }
        if (x >= c[count - 1].Threshold) { SampleChild(c[count - 1], phase, output, flags); return; }
        int lo = 0;
        for (int i = 0; i < count - 1; i++)
        {
            if (x >= c[i].Threshold && x <= c[i + 1].Threshold) { lo = i; break; }
        }
        float span = c[lo + 1].Threshold - c[lo].Threshold;
        float alpha = span > 1e-6f ? Mathf.Clamp01((x - c[lo].Threshold) / span) : 0f;
        if (alpha < 1e-4f) { SampleChild(c[lo], phase, output, flags); return; }
        if (alpha > 0.9999f) { SampleChild(c[lo + 1], phase, output, flags); return; }
        scratch[0].CopyFrom(Rig.Skeleton.RestPose);
        SampleChild(c[lo], phase, scratch[0], flags);
        scratch[1].CopyFrom(Rig.Skeleton.RestPose);
        SampleChild(c[lo + 1], phase, scratch[1], flags);
        weights[0] = 1f - alpha; weights[1] = alpha;
        PoseBlender.MixNormalized(output, scratch.AsSpan(0, 2), weights.AsSpan(0, 2));
    }

    void SampleBlend2D(CompiledMotion m, float phase, LocalPose output, byte[] flags, LocalPose[] scratch, float[] weights, float[] rawWeights)
    {
        var c = m.Children;
        int count = c.Length;
        if (count == 1) { SampleChild(c[0], phase, output, flags); return; }
        float x = m.ParamX >= 0 ? _values[m.ParamX] : 0f;
        float y = m.ParamY >= 0 ? _values[m.ParamY] : 0f;

        int exact = -1;
        for (int i = 0; i < count; i++)
        {
            float dx = c[i].X - x, dy = c[i].Y - y;
            if (dx * dx + dy * dy < 1e-8f) { exact = i; break; }
        }
        if (exact >= 0) { SampleChild(c[exact], phase, output, flags); return; }

        float sum = 0f;
        for (int i = 0; i < count; i++)
        {
            float dx = c[i].X - x, dy = c[i].Y - y;
            float w = 1f / (dx * dx + dy * dy + 1e-4f);
            rawWeights[i] = w; sum += w;
        }
        int used = 0;
        for (int i = 0; i < count && used < scratch.Length; i++)
        {
            float w = rawWeights[i] / sum;
            if (w < 0.005f) continue;
            scratch[used].CopyFrom(Rig.Skeleton.RestPose);
            SampleChild(c[i], phase, scratch[used], flags);
            weights[used] = w;
            used++;
        }
        if (used == 0)
        {
            int nearest = 0; float best = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                float dx = c[i].X - x, dy = c[i].Y - y; float d = dx * dx + dy * dy;
                if (d < best) { best = d; nearest = i; }
            }
            SampleChild(c[nearest], phase, output, flags);
            return;
        }
        if (used == 1) { output.CopyFrom(scratch[0]); return; }
        PoseBlender.MixNormalized(output, scratch.AsSpan(0, used), weights.AsSpan(0, used));
    }

    void SampleChild(CompiledBlendClip child, float phase, LocalPose target, byte[] flags)
    {
        if (child.Animation == null) return;
        SamplingJob.Run(child.Animation, phase * child.Duration, target);
        Rig.AccumulateFlags(child.Animation, flags);
    }
}
