using Orion.AnimationCore;
using CoreAnimation = Orion.AnimationCore.Animation;

namespace Orion.Animation;

/// <summary>
/// Runtime Motion Matching player: searches a <see cref="MotionMatchingDatabase"/> every update using the current pose
/// and a desired local-space velocity, jumps to the best matching clip frame when it differs from the ongoing playback,
/// crossfades from the previous pose, and writes the blended skeleton pose to the rig. The character transform is not
/// moved (the controller/desired velocity owns locomotion); the matched clip provides the in-place skeleton motion.
/// </summary>
public sealed class MotionMatchingPlayer
{
    public SkeletalRig Rig { get; }
    public MotionMatchingDatabase Database { get; private set; }
    public MotionMatchingConfig Config { get; }
    public LocalPose OutputPose => _output;
    public int CurrentClipIndex { get; private set; }
    public float CurrentTime { get; private set; }
    public int CurrentDatabaseFrame { get; private set; }
    public bool IsBlending => _prevClip >= 0 && _blendDuration > 1e-5f && _blendTime < _blendDuration;
    public float BlendProgress => _blendDuration > 1e-5f ? Mathf.Clamp01(_blendTime / _blendDuration) : 1f;
    public float LastSearchCost { get; private set; }
    public int LastSearchEvaluations { get; private set; }
    public Action<SkeletalRig, LocalPose, byte[], float> PostProcessPose;

    readonly List<AnimationClipData> _clips = new();
    readonly List<CoreAnimation> _compiled = new();
    public int ClipCount => _clips.Count;
    public IReadOnlyList<AnimationClipData> Clips => _clips;

    readonly int _n;
    readonly LocalPose _poseCurrent, _posePrevious, _output, _sampleLocal;
    readonly ModelPose _sampleModel;
    readonly byte[] _flagsCurrent, _flagsPrevious, _flagsOutput, _writeFlags, _lastWrittenFlags;
    float[] _query;
    int _prevClip = -1;
    float _prevTime;
    float _blendTime, _blendDuration;
    float _lastDt = 1f / 60f;

    MotionMatchingPlayer(SkeletalRig rig, MotionMatchingConfig config)
    {
        Rig = rig; Config = config; _n = rig.JointCount;
        _poseCurrent = new LocalPose(_n); _posePrevious = new LocalPose(_n); _output = new LocalPose(_n); _sampleLocal = new LocalPose(_n);
        _sampleModel = new ModelPose(_n);
        _flagsCurrent = new byte[_n]; _flagsPrevious = new byte[_n]; _flagsOutput = new byte[_n]; _writeFlags = new byte[_n]; _lastWrittenFlags = new byte[_n];
    }

    public static MotionMatchingPlayer Build(SkeletalRig rig, IReadOnlyList<AnimationClipData> clips, MotionMatchingConfig config = null)
    {
        if (rig == null || clips == null) return null;
        var cfg = config ?? new MotionMatchingConfig();
        var player = new MotionMatchingPlayer(rig, cfg);
        foreach (var clip in clips)
        {
            if (clip == null || !clip.HasSkeletonTracks) continue;
            var comp = rig.GetOrCompile(clip, null);
            if (comp == null || comp.Duration <= 1e-4f) continue;
            player._clips.Add(clip);
            player._compiled.Add(comp);
        }
        if (player._clips.Count == 0) return null;
        player.Database = MotionMatchingDatabase.Build(rig.Skeleton, player._compiled, cfg);
        if (player.Database.FrameCount == 0) return null;
        player._query = new float[player.Database.FeatureSize];
        player.CurrentClipIndex = 0;
        player.CurrentTime = 0f;
        player.CurrentDatabaseFrame = 0;
        return player;
    }

    float ClipDuration(int clipIndex) => clipIndex >= 0 && clipIndex < _compiled.Count ? MathF.Max(1e-5f, _compiled[clipIndex].Duration) : 1f;

    /// <summary>Jumps directly to a clip/time without blending (e.g. initial state or teleport).</summary>
    public void SetState(int clipIndex, float time = 0f)
    {
        if (clipIndex < 0 || clipIndex >= _clips.Count) return;
        CurrentClipIndex = clipIndex;
        CurrentTime = Mathf.Repeat(time, ClipDuration(clipIndex));
        _prevClip = -1; _blendTime = 0f; _blendDuration = 0f;
        CurrentDatabaseFrame = 0;
    }

    public void Update(float dt, bool advance, Vector3 desiredVelocityLocal)
    {
        if (!advance || dt <= 0f) { _lastDt = 0f; return; }
        _lastDt = Mathf.Clamp(dt, 0f, 0.05f);
        CurrentTime = Mathf.Repeat(CurrentTime + dt, ClipDuration(CurrentClipIndex));
        if (IsBlending) _blendTime += dt;

        // Query features from the current pose (before the match) and the desired local velocity.
        _sampleLocal.CopyFrom(Rig.Skeleton.RestPose);
        SamplingJob.Run(_compiled[CurrentClipIndex], Mathf.Clamp(CurrentTime, 0f, _compiled[CurrentClipIndex].Duration), _sampleLocal);
        LocalToModelJob.Run(Rig.Skeleton, _sampleLocal, _sampleModel, false);
        _query = Database.BuildQuery(_sampleModel, desiredVelocityLocal, _query);
        int best = Database.Search(_query, out float cost, CurrentClipIndex, CurrentTime, Config.ContinuityWeight);
        LastSearchCost = cost;
        LastSearchEvaluations = Database.FrameCount;
        if (best < 0) return;
        int bestClip = Database.ClipIndex[best];
        float bestTime = Database.Time[best];
        float jump = CircularDistance(bestTime, CurrentTime, ClipDuration(bestClip));
        float threshold = MathF.Max(Config.SwitchThreshold, dt * 1.5f);
        if (bestClip != CurrentClipIndex || jump > threshold)
        {
            _prevClip = CurrentClipIndex;
            _prevTime = CurrentTime;
            _blendDuration = MathF.Max(0f, Config.BlendDuration);
            _blendTime = 0f;
            CurrentClipIndex = bestClip;
            CurrentTime = bestTime;
            CurrentDatabaseFrame = best;
        }
    }

    static float CircularDistance(float a, float b, float duration)
    {
        float d = MathF.Abs(a - b);
        return MathF.Min(d, MathF.Max(0f, duration - d));
    }

    public void Evaluate()
    {
        Sample(_poseCurrent, _flagsCurrent, CurrentClipIndex, CurrentTime);
        if (_prevClip >= 0 && _blendDuration > 1e-5f && _blendTime < _blendDuration)
        {
            Sample(_posePrevious, _flagsPrevious, _prevClip, _prevTime);
            float alpha = Mathf.Clamp01(_blendTime / _blendDuration);
            _output.CopyFrom(_posePrevious);
            PoseBlender.Blend(_output, _poseCurrent, alpha);
            for (int j = 0; j < _n; j++) _flagsOutput[j] = (byte)(_flagsPrevious[j] | _flagsCurrent[j]);
        }
        else
        {
            _output.CopyFrom(_poseCurrent);
            Array.Copy(_flagsCurrent, _flagsOutput, _n);
        }
        PostProcessPose?.Invoke(Rig, _output, _flagsOutput, _lastDt);
        for (int j = 0; j < _n; j++) _writeFlags[j] = (byte)(_flagsOutput[j] | _lastWrittenFlags[j]);
        Rig.WriteMasked(_output, _writeFlags);
        Array.Copy(_flagsOutput, _lastWrittenFlags, _n);
    }

    void Sample(LocalPose pose, byte[] flags, int clipIndex, float time)
    {
        pose.CopyFrom(Rig.Skeleton.RestPose);
        Array.Clear(flags, 0, _n);
        var anim = _compiled[clipIndex];
        SamplingJob.Run(anim, Mathf.Clamp(time, 0f, anim.Duration), pose);
        Rig.AccumulateFlags(anim, flags);
    }
}
