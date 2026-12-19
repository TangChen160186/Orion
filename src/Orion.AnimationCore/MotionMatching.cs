namespace Orion.AnimationCore;

public sealed class MotionMatchingConfig
{
    /// <summary>Joint names whose local-space model positions form the pose feature. Empty = up to 6 evenly spaced joints.</summary>
    public string[] FeatureJointNames = Array.Empty<string>();
    public float PoseWeight = 1f;
    public float VelocityWeight = 1f;
    public float TrajectoryWeight = 1f;
    /// <summary>Horizon (seconds) used to derive the root velocity feature of database frames.</summary>
    public float VelocityHorizon = 0.15f;
    /// <summary>Future root offsets (seconds) forming the trajectory feature.</summary>
    public float[] TrajectorySteps = { 0.2f, 0.4f, 0.7f };
    public float SampleRate = 30f;
    /// <summary>Crossfade duration when the player jumps to a newly matched frame.</summary>
    public float BlendDuration = 0.15f;
    /// <summary>When true, trajectory/velocity sampling beyond the clip end wraps and adds the clip's loop root displacement.</summary>
    public bool WrapClips = true;
    /// <summary>Same-clip time jump (seconds) above which a match is treated as a new transition.</summary>
    public float SwitchThreshold = 0.15f;
    /// <summary>Soft penalty (per squared second of time jump) keeping the search on frames near the current playback
    /// time when feature costs tie, avoiding jitter between symmetric/ambiguous frames of the same clip.</summary>
    public float ContinuityWeight = 0.5f;
}

/// <summary>
/// Motion Matching feature database built offline from skeletal clips: every sampled frame stores a feature vector made
/// of (a) pose features (model-space joint positions relative to the root, normalized by skeleton height), (b) the root
/// velocity over <see cref="MotionMatchingConfig.VelocityHorizon"/> and (c) future root trajectory offsets at
/// <see cref="MotionMatchingConfig.TrajectorySteps"/>. Pose features are expressed in the character's local frame at
/// the current frame; velocity/trajectory are local-frame vectors too, so matching is independent of world position and
/// facing. Searching is a weighted mean-squared-distance scan over all frames.
/// </summary>
public sealed class MotionMatchingDatabase
{
    public Skeleton Skeleton { get; private set; }
    public int FrameCount { get; private set; }
    public int FeatureSize { get; private set; }
    public float[] Features { get; private set; } = Array.Empty<float>();
    public int[] ClipIndex { get; private set; } = Array.Empty<int>();
    public float[] Time { get; private set; } = Array.Empty<float>();
    public float[] ClipDuration { get; private set; } = Array.Empty<float>();
    public int[] FeatureJoints { get; private set; } = Array.Empty<int>();
    public float[] TrajectorySteps { get; private set; } = Array.Empty<float>();
    public float VelocityHorizon { get; private set; }
    public float SampleRate { get; private set; }
    public float Height { get; private set; }
    public float PoseWeight { get; private set; }
    public float VelocityWeight { get; private set; }
    public float TrajectoryWeight { get; private set; }
    public bool WrapClips { get; private set; }

    public int PoseFeatureCount => FeatureJoints.Length * 3;
    public int VelocityOffset => PoseFeatureCount;
    public int TrajectoryOffset => PoseFeatureCount + 3;

    public static MotionMatchingDatabase Build(Skeleton skeleton, IReadOnlyList<Animation> clips, MotionMatchingConfig config = null)
    {
        if (skeleton == null) throw new ArgumentNullException(nameof(skeleton));
        if (clips == null) throw new ArgumentNullException(nameof(clips));
        var cfg = config ?? new MotionMatchingConfig();
        var db = new MotionMatchingDatabase { Skeleton = skeleton };
        db.TrajectorySteps = cfg.TrajectorySteps is { Length: > 0 } ? (float[])cfg.TrajectorySteps.Clone() : new[] { 0.2f, 0.4f, 0.7f };
        db.VelocityHorizon = cfg.VelocityHorizon > 1e-4f ? cfg.VelocityHorizon : 0.15f;
        db.SampleRate = cfg.SampleRate > 0.1f ? cfg.SampleRate : 30f;
        db.PoseWeight = cfg.PoseWeight; db.VelocityWeight = cfg.VelocityWeight; db.TrajectoryWeight = cfg.TrajectoryWeight;
        db.WrapClips = cfg.WrapClips;

        int jn = skeleton.JointCount;
        var feat = new List<int>();
        if (cfg.FeatureJointNames != null)
        {
            foreach (var name in cfg.FeatureJointNames)
            {
                if (string.IsNullOrEmpty(name)) continue;
                int j = skeleton.FindJoint(name);
                if (j < 0)
                    for (int k = 0; k < jn; k++) { string p = skeleton.GetJointPath(k); if (p.EndsWith("/" + name, StringComparison.Ordinal)) { j = k; break; } }
                if (j >= 0 && !feat.Contains(j)) feat.Add(j);
                if (feat.Count >= 8) break;
            }
        }
        if (feat.Count == 0 && jn > 0)
        {
            int want = Math.Min(6, jn);
            for (int i = 0; i < want; i++)
            {
                int idx = want == 1 ? 0 : (int)MathF.Round(i * (jn - 1) / (float)(want - 1));
                if (!feat.Contains(idx)) feat.Add(idx);
            }
        }
        db.FeatureJoints = feat.ToArray();
        db.FeatureSize = feat.Count * 3 + 3 + db.TrajectorySteps.Length * 3;

        var restModel = new ModelPose(jn);
        LocalToModelJob.Run(skeleton, skeleton.RestPose, restModel, false);
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int j = 0; j < jn; j++) { float y = restModel.Positions[j].y; if (y < minY) minY = y; if (y > maxY) maxY = y; }
        float height = maxY - minY;
        if (height < 1e-4f)
        {
            float r = 0f;
            for (int j = 0; j < jn; j++) { float m = restModel.Positions[j].magnitude; if (m > r) r = m; }
            height = r;
        }
        db.Height = height > 1e-5f ? height : 1f;

        var clipDurations = new float[clips.Count];
        var framesPerClip = new int[clips.Count];
        var loopDelta = new Vector3[clips.Count];
        var local = new LocalPose(jn);
        var model = new ModelPose(jn);

        void SampleRaw(int ci, float t, LocalPose loc, ModelPose mod)
        {
            var anim = clips[ci];
            float dur = MathF.Max(1e-5f, anim.Duration);
            loc.CopyFrom(skeleton.RestPose);
            SamplingJob.Run(anim, Mathf.Clamp(t, 0f, dur), loc);
            LocalToModelJob.Run(skeleton, loc, mod, false);
        }
        void SampleAt(int ci, float t, LocalPose loc, ModelPose mod)
        {
            var anim = clips[ci];
            float dur = MathF.Max(1e-5f, anim.Duration);
            float cycles = 0f, tw = t;
            if (db.WrapClips)
            {
                cycles = MathF.Floor(tw / dur);
                tw -= cycles * dur;
                if (tw < 0f) tw = 0f; else if (tw >= dur) tw = dur - 1e-5f;
            }
            else tw = Mathf.Clamp(tw, 0f, dur);
            loc.CopyFrom(skeleton.RestPose);
            SamplingJob.Run(anim, tw, loc);
            LocalToModelJob.Run(skeleton, loc, mod, false);
            if (db.WrapClips && cycles != 0f) mod.Positions[0] = mod.Positions[0] + loopDelta[ci] * cycles;
        }

        for (int ci = 0; ci < clips.Count; ci++)
        {
            float dur = clips[ci] != null ? MathF.Max(0f, clips[ci].Duration) : 0f;
            clipDurations[ci] = dur;
            framesPerClip[ci] = dur > 1e-4f ? Math.Max(1, (int)MathF.Round(dur * db.SampleRate)) : 0;
            if (framesPerClip[ci] > 0)
            {
                SampleRaw(ci, 0f, local, model);
                Vector3 start = model.Positions[0];
                SampleRaw(ci, dur, local, model);
                loopDelta[ci] = model.Positions[0] - start;
            }
        }

        int total = 0;
        for (int ci = 0; ci < clips.Count; ci++) total += framesPerClip[ci];
        db.FrameCount = total;
        db.Features = new float[total * db.FeatureSize];
        db.ClipIndex = new int[total];
        db.Time = new float[total];
        db.ClipDuration = new float[total];

        int frame = 0;
        var modelH = new ModelPose(jn);
        var modelS = new ModelPose(jn);
        for (int ci = 0; ci < clips.Count; ci++)
        {
            if (framesPerClip[ci] == 0) continue;
            float dur = clipDurations[ci];
            for (int f = 0; f < framesPerClip[ci]; f++)
            {
                float t = MathF.Min(dur - 1e-5f, f / db.SampleRate);
                db.ClipIndex[frame] = ci;
                db.Time[frame] = t;
                db.ClipDuration[frame] = dur;
                int o = frame * db.FeatureSize;

                SampleAt(ci, t, local, model);
                Vector3 rootPos = model.Positions[0];
                Quaternion rootInv = model.Rotations[0].Inverse();
                for (int k = 0; k < db.FeatureJoints.Length; k++)
                {
                    Vector3 rel = rootInv * (model.Positions[db.FeatureJoints[k]] - rootPos) / db.Height;
                    db.Features[o + k * 3] = rel.x; db.Features[o + k * 3 + 1] = rel.y; db.Features[o + k * 3 + 2] = rel.z;
                }
                SampleAt(ci, t + db.VelocityHorizon, local, modelH);
                Vector3 velWorld = (modelH.Positions[0] - rootPos) / db.VelocityHorizon;
                Vector3 velLocal = rootInv * velWorld / db.Height;
                int vo = o + db.VelocityOffset;
                db.Features[vo] = velLocal.x; db.Features[vo + 1] = velLocal.y; db.Features[vo + 2] = velLocal.z;
                for (int s = 0; s < db.TrajectorySteps.Length; s++)
                {
                    SampleAt(ci, t + db.TrajectorySteps[s], local, modelS);
                    Vector3 rel = rootInv * (modelS.Positions[0] - rootPos) / db.Height;
                    int to = o + db.TrajectoryOffset + s * 3;
                    db.Features[to] = rel.x; db.Features[to + 1] = rel.y; db.Features[to + 2] = rel.z;
                }
                frame++;
            }
        }
        return db;
    }

    /// <summary>Builds a query feature vector from the current pose model and the desired local-space velocity.</summary>
    public float[] BuildQuery(ModelPose currentPose, Vector3 desiredVelocityLocal, float[] destination = null)
    {
        if (currentPose == null) throw new ArgumentNullException(nameof(currentPose));
        if (destination == null || destination.Length != FeatureSize) destination = new float[FeatureSize];
        Array.Clear(destination, 0, FeatureSize);
        Vector3 rootPos = currentPose.Positions[0];
        Quaternion rootInv = currentPose.Rotations[0].Inverse();
        for (int k = 0; k < FeatureJoints.Length; k++)
        {
            Vector3 rel = rootInv * (currentPose.Positions[FeatureJoints[k]] - rootPos) / Height;
            destination[k * 3] = rel.x; destination[k * 3 + 1] = rel.y; destination[k * 3 + 2] = rel.z;
        }
        Vector3 vel = desiredVelocityLocal / Height;
        destination[VelocityOffset] = vel.x; destination[VelocityOffset + 1] = vel.y; destination[VelocityOffset + 2] = vel.z;
        for (int s = 0; s < TrajectorySteps.Length; s++)
        {
            Vector3 p = vel * TrajectorySteps[s];
            int to = TrajectoryOffset + s * 3;
            destination[to] = p.x; destination[to + 1] = p.y; destination[to + 2] = p.z;
        }
        return destination;
    }

    /// <summary>Returns the database frame with the lowest weighted feature distance to <paramref name="query"/>.
    /// When <paramref name="continuityWeight"/> &gt; 0, frames of <paramref name="preferredClip"/> get a soft penalty
    /// proportional to their circular time distance from <paramref name="preferredTime"/> so ambiguous matches stay
    /// on the current playback phase.</summary>
    public int Search(float[] query, out float cost, int preferredClip = -1, float preferredTime = 0f, float continuityWeight = 0f)
    {
        if (query == null) throw new ArgumentNullException(nameof(query));
        if (query.Length < FeatureSize) throw new ArgumentException("Query vector is smaller than the database feature size.", nameof(query));
        cost = float.MaxValue;
        int best = 0;
        if (FrameCount == 0) return -1;
        int poseCount = Math.Max(1, PoseFeatureCount);
        int trajCount = Math.Max(1, TrajectorySteps.Length * 3);
        for (int f = 0; f < FrameCount; f++)
        {
            int o = f * FeatureSize;
            float poseSum = 0f;
            for (int i = 0; i < PoseFeatureCount; i++) { float d = query[i] - Features[o + i]; poseSum += d * d; }
            float velSum = 0f;
            int vo = VelocityOffset;
            for (int i = 0; i < 3; i++) { float d = query[vo + i] - Features[o + vo + i]; velSum += d * d; }
            float trajSum = 0f;
            int to = TrajectoryOffset;
            int tc = TrajectorySteps.Length * 3;
            for (int i = 0; i < tc; i++) { float d = query[to + i] - Features[o + to + i]; trajSum += d * d; }
            float c = PoseWeight * poseSum / poseCount + VelocityWeight * velSum / 3f + TrajectoryWeight * trajSum / trajCount;
            if (continuityWeight > 0f && preferredClip >= 0 && ClipIndex[f] == preferredClip)
            {
                float dur = ClipDuration[f];
                float dt = MathF.Abs(Time[f] - preferredTime);
                if (dur > 1e-5f) dt = MathF.Min(dt, MathF.Max(0f, dur - dt));
                c += continuityWeight * dt * dt;
            }
            if (c < cost) { cost = c; best = f; }
        }
        return best;
    }
}
