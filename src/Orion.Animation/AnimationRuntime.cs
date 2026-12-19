using Orion.Assets;
using Orion.AnimationCore;

namespace Orion.Animation;

public struct PoseState
{
    public Vector3 Position;
    public Vector3 Euler;
    public Vector3 Scale;
}

/// <summary>Holds sampled local transforms for a hierarchy and blends animation clips into it.</summary>
public sealed class PoseBuffer
{
    readonly Dictionary<Transform, PoseState> _poses = new();
    public Transform Root { get; private set; }

    public void Capture(Transform root)
    {
        Root = root;
        _poses.Clear();
        CaptureRecursive(root);
    }

    void CaptureRecursive(Transform t)
    {
        _poses[t] = new PoseState { Position = t.LocalPosition, Euler = t.LocalRotation.eulerAngles, Scale = t.LocalScale };
        for (int i = 0; i < t.ChildCount; i++) CaptureRecursive(t.GetChild(i));
    }

    public Transform Resolve(string path)
    {
        if (Root == null) return null;
        if (string.IsNullOrEmpty(path)) return Root;
        return Root.Find(path);
    }

    public PoseState Get(Transform t) => _poses.TryGetValue(t, out var p) ? p : new PoseState { Position = t.LocalPosition, Euler = t.LocalRotation.eulerAngles, Scale = t.LocalScale };

    /// <summary>Samples a clip at the given time and blends it into the buffer. weight=1 overwrites the captured pose.</summary>
    public void Sample(AnimationClipData clip, float time, float weight)
    {
        if (clip == null || Root == null || weight <= 0f) return;
        foreach (var b in clip.Bindings)
        {
            var t = Resolve(b.Path);
            if (t == null) continue;
            if (!_poses.TryGetValue(t, out var p)) { p = new PoseState { Position = t.LocalPosition, Euler = t.LocalRotation.eulerAngles, Scale = t.LocalScale }; _poses[t] = p; }
            float v = b.Curve.Evaluate(time);
            switch (b.Property)
            {
                case AnimatedProperty.LocalPositionX: p.Position.x = Mathf.Lerp(p.Position.x, v, weight); break;
                case AnimatedProperty.LocalPositionY: p.Position.y = Mathf.Lerp(p.Position.y, v, weight); break;
                case AnimatedProperty.LocalPositionZ: p.Position.z = Mathf.Lerp(p.Position.z, v, weight); break;
                case AnimatedProperty.LocalEulerX: p.Euler.x = Mathf.LerpAngle(p.Euler.x, v, weight); break;
                case AnimatedProperty.LocalEulerY: p.Euler.y = Mathf.LerpAngle(p.Euler.y, v, weight); break;
                case AnimatedProperty.LocalEulerZ: p.Euler.z = Mathf.LerpAngle(p.Euler.z, v, weight); break;
                case AnimatedProperty.LocalScaleX: p.Scale.x = Mathf.Lerp(p.Scale.x, v, weight); break;
                case AnimatedProperty.LocalScaleY: p.Scale.y = Mathf.Lerp(p.Scale.y, v, weight); break;
                case AnimatedProperty.LocalScaleZ: p.Scale.z = Mathf.Lerp(p.Scale.z, v, weight); break;
            }
            _poses[t] = p;
        }
    }

    public void Apply()
    {
        foreach (var kv in _poses)
        {
            var t = kv.Key; if (t == null || t.IsDestroyed) continue;
            var p = kv.Value;
            t.LocalPosition = p.Position;
            t.LocalRotation = Quaternion.Euler(p.Euler);
            t.LocalScale = p.Scale;
        }
    }
}

/// <summary>
/// Applies imported skeletal animation tracks (glTF bone animations) to a transform hierarchy. Track paths are relative to the
/// "Skeleton" child of <c>root</c> (e.g. "Skeleton/RootNode/RobotArmature/Bone/Body").
/// </summary>
public static class SkeletalPose
{
    static Transform Resolve(Transform root, string path, Dictionary<string, Transform> cache)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (cache != null && cache.TryGetValue(path, out var cached)) return cached;
        Transform found = root.Find("Skeleton/" + path);
        if (found == null) found = root.Find(path);
        cache?.Add(path, found);
        return found;
    }

    /// <summary>Samples every bone track of the clip at <paramref name="time"/> and writes local TRS to the resolved transforms.
    /// Returns the number of tracks that found their target bone.</summary>
    public static int Apply(Transform root, AnimationClipData clip, float time, float weight = 1f, Dictionary<string, Transform> cache = null)
    {
        if (root == null || clip == null || !clip.HasSkeletonTracks) return 0;
        int applied = 0;
        float w = Mathf.Clamp01(weight);
        foreach (var tr in clip.SkeletonTracks)
        {
            var t = Resolve(root, tr.Path, cache);
            if (t == null) continue;
            switch (tr.Target)
            {
                case SkeletonTrackTarget.Translation:
                    {
                        var v = tr.EvaluateVector(time);
                        t.LocalPosition = w >= 0.999f ? v : Vector3.Lerp(t.LocalPosition, v, w);
                        break;
                    }
                case SkeletonTrackTarget.Rotation:
                    {
                        var q = tr.EvaluateRotation(time);
                        t.LocalRotation = w >= 0.999f ? q : Quaternion.Slerp(t.LocalRotation, q, w);
                        break;
                    }
                case SkeletonTrackTarget.Scale:
                    {
                        var s = tr.EvaluateVector(time);
                        t.LocalScale = w >= 0.999f ? s : Vector3.Lerp(t.LocalScale, s, w);
                        break;
                    }
            }
            applied++;
        }
        return applied;
    }

    /// <summary>Number of tracks in a clip that resolve to a bone under <paramref name="root"/>.</summary>
    public static int CountResolved(Transform root, AnimationClipData clip)
    {
        if (root == null || clip == null) return 0;
        int n = 0;
        foreach (var tr in clip.SkeletonTracks) if (Resolve(root, tr.Path, null) != null) n++;
        return n;
    }
}

/// <summary>Per-Animator playback state (clip playback for transform-curve / imported skeletal clips, or an Animator Controller state machine).</summary>
public sealed class AnimatorRuntime
{
    public Animator Component;
    public AnimationClipData Clip;
    public float Time;
    public bool Playing;
    public float Speed = 1f;
    public bool Loop = true;

    /// <summary>Raised when playback crosses an event frame of the played clip (single clip, controller state or controller).</summary>
    public event Action<string> AnimationEvent;
    /// <summary>Raised when the Animator Controller switches between states (from, to).</summary>
    public event Action<string, string> StateChanged;

    bool _initialized;
    readonly PoseBuffer _buffer = new();
    readonly Dictionary<string, Transform> _boneCache = new();
    AnimationClipData _cachedClip;
    SkeletalClipPlayer _skeletalPlayer;
    AnimationClipData _skeletalPlayerClip;
    Transform _skeletalPlayerRoot;
    RootMotionState _rootMotion;
    readonly ModelPose _ikModel = new();
    readonly LocalPose _ikLocal = new();
    byte[] _singleFlags, _singleLastFlags, _singleWriteFlags;
    int _lodPhase;
    bool _parallelPrepared;
    float _lastDt = 1f / 60f;

    internal bool ParallelPrepared => _parallelPrepared;

    /// <summary>Animation LOD: returns true on frames where this runtime should update (every <paramref name="interval"/>-th frame, first frame included).</summary>
    internal bool LodTick(int interval)
    {
        if (interval <= 1) { _lodPhase = 0; return true; }
        bool update = _lodPhase == 0;
        _lodPhase = (_lodPhase + 1) % interval;
        return update;
    }

    /// <summary>Builds the controller runtime / skeletal player ahead of time so parallel Evaluate calls only sample and write poses.</summary>
    internal void PrepareForParallel()
    {
        _parallelPrepared = true;
        if (Component == null || Component.GameObject == null) return;
        if (EnsureController()) return;
        if (Clip == null || !Clip.HasSkeletonTracks) return;
        var root = Component.Transform;
        if (!ReferenceEquals(_skeletalPlayerClip, Clip) || !ReferenceEquals(_skeletalPlayerRoot, root))
        {
            _skeletalPlayerClip = Clip;
            _skeletalPlayerRoot = root;
            _skeletalPlayer = SkeletalClipPlayer.Build(root, Clip, Component.ClipGuid);
            _rootMotion = default;
            _singleFlags = _singleLastFlags = _singleWriteFlags = null;
        }
    }

    // controller state
    AnimatorControllerData _controllerData;
    AnimatorControllerData _controllerDataRef;
    string _controllerGuid = "";
    Transform _controllerRoot;
    AnimatorControllerRuntime _controller;

    /// <summary>Skeletal clip player built on Orion.AnimationCore (compressed sampler); null for curve-only clips / controllers.</summary>
    public SkeletalClipPlayer SkeletalPlayer => _skeletalPlayer;
    /// <summary>State machine runtime when a Controller is assigned and loaded; otherwise null.</summary>
    public AnimatorControllerRuntime ControllerRuntime => _controller;
    public bool HasController => _controller != null;
    public string CurrentStateName => _controller != null ? _controller.CurrentStateName : "";

    public float Length => Clip?.Length ?? 0f;
    public float NormalizedTime => _controller != null ? _controller.NormalizedTime : (Length > 1e-5f ? Mathf.Repeat(Time, Length) / Length : 0f);

    void EnsureInitialized()
    {
        if (_initialized || Component == null) return;
        _initialized = true;
        Speed = Component.Speed; Loop = Component.Loop;
        Playing = Component.PlayOnAwake;
    }

    bool EnsureController()
    {
        var comp = Component;
        if (comp == null || comp.GameObject == null) return false;
        string guid = comp.ControllerGuid ?? "";
        if (guid.Length == 0) { _controller = null; _controllerDataRef = null; _controllerGuid = ""; _controllerRoot = null; return false; }
        var root = comp.Transform;
        // Failed loads are cached per (guid, root) as well, so a missing controller does not reload every frame.
        if (_controller == null && _controllerGuid == guid && ReferenceEquals(_controllerRoot, root)) return false;
        if (_controller != null && _controllerGuid == guid && ReferenceEquals(_controllerRoot, root) && ReferenceEquals(_controllerDataRef, _controllerData)) return true;
        _controllerGuid = guid; _controllerRoot = root;
        var data = AssetDatabase.LoadController(guid);
        _controllerData = data;
        if (data == null || data.States.Count == 0) { _controller = null; _controllerDataRef = null; return false; }
        var rig = SkeletalRig.Build(root);
        if (rig == null || rig.JointCount == 0) { _controller = null; _controllerDataRef = data; return false; }
        var rt = new AnimatorControllerRuntime(rig, data, AssetDatabase.LoadClip) { ApplyRootMotion = comp.ApplyRootMotion, Playing = Playing, Speed = Speed };
        rt.AnimationEvent += FireAnimEvent;
        rt.StateChanged += OnControllerStateChanged;
        rt.PostProcessPose = (r, pose, flags, dt) => IKConstraintSolver.Apply(comp.GameObject, r, pose, flags, _ikModel, _ikLocal, dt);
        _controller = rt;
        _controllerDataRef = data;
        return true;
    }

    void FireAnimEvent(string name) => AnimationEvent?.Invoke(name);
    void OnControllerStateChanged(string from, string to) => StateChanged?.Invoke(from, to);

    public void Update(float dt, bool advance)
    {
        EnsureInitialized();
        if (Component == null) return;
        _lastDt = Playing && advance ? Mathf.Clamp(dt, 0f, 0.05f) : 0f;
        if (EnsureController())
        {
            _controller.Playing = Playing;
            _controller.Speed = Speed;
            _controller.ApplyRootMotion = Component.ApplyRootMotion;
            _controller.Update(dt, advance);
            return;
        }
        if (Clip == null) return;
        if (Playing && advance)
        {
            float prev = Time;
            float len = Clip.Length;
            Time += dt * Speed;
            bool wrapped = false;
            if (Loop)
            {
                if (Time > len) { Time = Mathf.Repeat(Time, len); wrapped = true; }
                if (Time < 0f) { Time = Mathf.Repeat(Time, len); wrapped = true; }
            }
            else
            {
                if (Time > len) { Time = len; Playing = false; }
                if (Time < 0f) Time = 0f;
            }
            if (Clip.Events.Count > 0) AnimationEventDispatch.FireClipEvents(Clip, prev, Time, wrapped, FireAnimEvent);
        }
    }

    public void Evaluate()
    {
        if (Component == null || Component.GameObject == null) return;
        if (EnsureController())
        {
            _controller.Evaluate();
            if (_controller.GetMorphClip(out float morphTime) is { } morphClip) MorphTrackApplier.Apply(Component.GameObject, morphClip, morphTime);
            return;
        }
        if (Clip == null) return;
        if (!ReferenceEquals(_cachedClip, Clip)) { _cachedClip = Clip; _boneCache.Clear(); }
        if (Clip.HasSkeletonTracks)
        {
            var root = Component.Transform;
            // Compiled once per (clip, skeleton): the player resolves bone paths and owns the compressed Animation.
            if (!ReferenceEquals(_skeletalPlayerClip, Clip) || !ReferenceEquals(_skeletalPlayerRoot, root))
            {
                _skeletalPlayerClip = Clip;
                _skeletalPlayerRoot = root;
                _skeletalPlayer = SkeletalClipPlayer.Build(root, Clip, Component.ClipGuid);
                _rootMotion = default;
                _singleFlags = _singleLastFlags = _singleWriteFlags = null;
            }
            if (_skeletalPlayer != null)
            {
                var rig = _skeletalPlayer.Rig;
                var anim = _skeletalPlayer.CompiledAnimation;
                var pose = _skeletalPlayer.Pose;
                _skeletalPlayer.SamplePose(Time);
                RootMotion.Apply(root, rig.Skeleton, pose, Component.ApplyRootMotion, ref _rootMotion);
                int n = rig.JointCount;
                if (_singleFlags == null || _singleFlags.Length != n)
                {
                    _singleFlags = new byte[n]; _singleLastFlags = new byte[n]; _singleWriteFlags = new byte[n];
                }
                else Array.Clear(_singleFlags, 0, n);
                rig.AccumulateFlags(anim, _singleFlags);
                IKConstraintSolver.Apply(Component.GameObject, rig, pose, _singleFlags, _ikModel, _ikLocal, _lastDt);
                for (int j = 0; j < n; j++) _singleWriteFlags[j] = (byte)(_singleFlags[j] | _singleLastFlags[j]);
                rig.WriteMasked(pose, _singleWriteFlags);
                Array.Copy(_singleFlags, _singleLastFlags, n);
            }
            else SkeletalPose.Apply(root, Clip, Time, 1f, _boneCache);
        }
        if (Clip.Bindings.Count > 0)
        {
            _buffer.Capture(Component.Transform);
            _buffer.Sample(Clip, Time, 1f);
            _buffer.Apply();
        }
        if (Clip.HasMorphTracks) MorphTrackApplier.Apply(Component.GameObject, Clip, Time);
    }

    public void Play() => Playing = true;
    public void Pause() => Playing = false;
    public void Stop() { Playing = false; Time = 0; }
    public void Sample(float time) { Time = time; Evaluate(); }

    // ---- Animator Controller convenience proxies (no-ops when no controller is assigned)
    public void SetFloat(string name, float value) { if (EnsureController()) _controller.SetFloat(name, value); }
    public float GetFloat(string name) => EnsureController() ? _controller.GetFloat(name) : 0f;
    public void SetInt(string name, int value) { if (EnsureController()) _controller.SetInt(name, value); }
    public int GetInt(string name) => EnsureController() ? _controller.GetInt(name) : 0;
    public void SetBool(string name, bool value) { if (EnsureController()) _controller.SetBool(name, value); }
    public bool GetBool(string name) => EnsureController() && _controller.GetBool(name);
    public void SetTrigger(string name) { if (EnsureController()) _controller.SetTrigger(name); }
    public void ResetTrigger(string name) { if (EnsureController()) _controller.ResetTrigger(name); }
    public bool CrossFade(string stateName, float duration = 0.15f) => EnsureController() && _controller.CrossFade(stateName, duration);
}

/// <summary>Drives all Animator components in a scene.</summary>
public sealed class AnimationSystem
{
    readonly Dictionary<Animator, AnimatorRuntime> _runtimes = new();
    public IEnumerable<AnimatorRuntime> Runtimes => _runtimes.Values;

    /// <summary>When true, Animator update + evaluation runs in parallel across characters (runtimes are prepared
    /// sequentially on their first frame, then sampled/blended/IK/written concurrently).</summary>
    public bool ParallelUpdate = false;

    /// <summary>Enables distance-based update throttling relative to <see cref="LodViewPosition"/>: within
    /// <see cref="LodNearDistance"/> updates every frame, up to <see cref="LodFarDistance"/> every 2nd frame, beyond it
    /// every 4th frame (skipped frames keep the last pose).</summary>
    public bool AnimationLod = false;
    public Vector3 LodViewPosition;
    public float LodNearDistance = 15f;
    public float LodFarDistance = 40f;

    public AnimatorRuntime GetRuntime(Animator a)
    {
        if (a == null) return null;
        if (!_runtimes.TryGetValue(a, out var rt))
        {
            rt = new AnimatorRuntime { Component = a };
            rt.Clip = Assets.AssetDatabase.LoadClip(a.ClipGuid);
            _runtimes[a] = rt;
        }
        return rt;
    }

    public void RefreshClips()
    {
        foreach (var kv in _runtimes) kv.Value.Clip = Assets.AssetDatabase.LoadClip(kv.Key.ClipGuid);
    }

    public void Update(Scene scene, float dt, bool advance)
    {
        // prune destroyed
        foreach (var k in _runtimes.Keys.Where(k => k == null || k.IsDestroyed).ToList()) _runtimes.Remove(k);
        var animators = scene.FindComponents<Animator>().ToArray();
        var active = new List<AnimatorRuntime>(animators.Length);
        foreach (var a in animators)
        {
            if (!a.Enabled || !a.GameObject.ActiveInHierarchy) continue;
            var rt = GetRuntime(a);
            if (AnimationLod)
            {
                float dist = (a.Transform.Position - LodViewPosition).magnitude;
                int interval = dist > LodFarDistance ? 4 : dist > LodNearDistance ? 2 : 1;
                if (!rt.LodTick(interval)) continue;
            }
            active.Add(rt);
        }
        if (active.Count == 0) return;
        if (ParallelUpdate && active.Count > 1)
        {
            for (int i = 0; i < active.Count; i++) if (!active[i].ParallelPrepared) active[i].PrepareForParallel();
            System.Threading.Tasks.Parallel.For(0, active.Count, i =>
            {
                var rt = active[i];
                rt.Update(dt, advance);
                rt.Evaluate();
            });
        }
        else
        {
            for (int i = 0; i < active.Count; i++)
            {
                var rt = active[i];
                rt.Update(dt, advance);
                rt.Evaluate();
            }
        }
    }

    public void EvaluateAll(Scene scene)
    {
        foreach (var a in scene.FindComponents<Animator>().ToArray())
        {
            if (!a.Enabled || !a.GameObject.ActiveInHierarchy) continue;
            var rt = GetRuntime(a);
            rt.Evaluate();
        }
    }

    public void Reset() => _runtimes.Clear();
}

/// <summary>1D blend tree (threshold + clip), Unity Animator blend tree equivalent.</summary>
public sealed class BlendTree1D
{
    public struct Child { public float Threshold; public string ClipGuid; }
    public readonly List<Child> Children = new();

    public void Evaluate(AssetDatabaseLoader loader, float parameter, PoseBuffer buffer, float time, float weight)
    {
        if (Children.Count == 0) return;
        var sorted = Children.OrderBy(c => c.Threshold).ToList();
        if (parameter <= sorted[0].Threshold) { Sample(loader, sorted[0].ClipGuid, buffer, time, weight); return; }
        if (parameter >= sorted[^1].Threshold) { Sample(loader, sorted[^1].ClipGuid, buffer, time, weight); return; }
        for (int i = 0; i < sorted.Count - 1; i++)
        {
            if (parameter >= sorted[i].Threshold && parameter <= sorted[i + 1].Threshold)
            {
                float span = sorted[i + 1].Threshold - sorted[i].Threshold;
                float t = span > 1e-5f ? (parameter - sorted[i].Threshold) / span : 0f;
                if (t < 0.999f) Sample(loader, sorted[i].ClipGuid, buffer, time, weight);
                if (t > 0.001f) Sample(loader, sorted[i + 1].ClipGuid, buffer, time, weight * t);
                return;
            }
        }
    }

    void Sample(AssetDatabaseLoader loader, string guid, PoseBuffer buffer, float time, float weight)
    {
        var clip = loader(guid);
        if (clip != null) buffer.Sample(clip, time, weight);
    }
}

public delegate AnimationClipData AssetDatabaseLoader(string guid);
