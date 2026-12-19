namespace Orion.AnimationCore;

/// <summary>Maps every target skeleton joint to a source skeleton joint (or -1 when unmapped). Built by joint name with
/// optional overrides (target joint name or path -> source joint name or path).</summary>
public sealed class SkeletonRetargetMap
{
    public int[] TargetToSource { get; }

    public SkeletonRetargetMap(int[] targetToSource)
    {
        TargetToSource = targetToSource != null ? (int[])targetToSource.Clone() : Array.Empty<int>();
    }

    public static SkeletonRetargetMap BuildByName(Skeleton source, Skeleton target, IReadOnlyDictionary<string, string> overrides = null)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (target == null) throw new ArgumentNullException(nameof(target));
        var map = new int[target.JointCount];
        for (int j = 0; j < target.JointCount; j++)
        {
            int s;
            bool overridden = false;
            string sv = null;
            if (overrides != null)
            {
                string tp = target.GetJointPath(j), tn = target.JointNames[j];
                if (overrides.TryGetValue(tp, out sv) || overrides.TryGetValue(tn, out sv)) overridden = true;
            }
            // An explicit override always wins; an invalid override target clears the mapping instead of falling back to names.
            s = overridden ? Resolve(source, sv) : Resolve(source, target.JointNames[j]);
            map[j] = s;
        }
        return new SkeletonRetargetMap(map);
    }

    static int Resolve(Skeleton source, string nameOrPath)
    {
        if (string.IsNullOrEmpty(nameOrPath)) return -1;
        int i = source.FindJoint(nameOrPath);
        if (i >= 0) return i;
        for (int j = 0; j < source.JointCount; j++)
        {
            string p = source.GetJointPath(j);
            if (p == nameOrPath || p.EndsWith("/" + nameOrPath, StringComparison.Ordinal)) return j;
        }
        return -1;
    }
}

/// <summary>
/// Rest-pose-relative pose retargeting between two skeletons. Rotations are transferred in model space as deltas from
/// each joint's rest orientation (so a T-pose source drives any target rest orientation, and proportions / rest local
/// rotations differences are compensated); translations copy the local delta from the source rest pose scaled by
/// <see cref="TranslationScale"/> (default = target rest height / source rest height); scales and unmapped joints keep
/// the target rest pose.
/// </summary>
public sealed class PoseRetargeter
{
    public Skeleton Source { get; }
    public Skeleton Target { get; }
    public SkeletonRetargetMap Map { get; }
    public float TranslationScale { get; set; }

    readonly ModelPose _sourceModel, _sourceRestModel, _targetRestModel;
    readonly Quaternion[] _targetModelRot;

    public PoseRetargeter(Skeleton source, Skeleton target, SkeletonRetargetMap map = null, float? translationScale = null)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Target = target ?? throw new ArgumentNullException(nameof(target));
        Map = map ?? SkeletonRetargetMap.BuildByName(source, target);
        if (Map.TargetToSource.Length != target.JointCount) throw new ArgumentException("Retarget map length must match the target joint count.", nameof(map));
        _sourceModel = new ModelPose(source.JointCount);
        _sourceRestModel = new ModelPose(source.JointCount);
        _targetRestModel = new ModelPose(target.JointCount);
        _targetModelRot = new Quaternion[target.JointCount];
        LocalToModelJob.Run(source, source.RestPose, _sourceRestModel, false);
        LocalToModelJob.Run(target, target.RestPose, _targetRestModel, false);
        if (translationScale.HasValue) TranslationScale = translationScale.Value;
        else
        {
            float sh = HeightExtent(_sourceRestModel), th = HeightExtent(_targetRestModel);
            TranslationScale = sh > 1e-5f && th > 1e-5f ? th / sh : 1f;
        }
    }

    static float HeightExtent(ModelPose model)
    {
        int n = model.JointCount;
        if (n == 0) return 0f;
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int j = 0; j < n; j++) { float y = model.Positions[j].y; if (y < minY) minY = y; if (y > maxY) maxY = y; }
        float extent = maxY - minY;
        if (extent > 1e-4f) return extent;
        // Degenerate horizontal skeleton: use the bounding radius of rest joint positions instead.
        float r = 0f;
        for (int j = 0; j < n; j++) { float m = model.Positions[j].magnitude; if (m > r) r = m; }
        return r;
    }

    /// <summary>Retargets <paramref name="sourceLocal"/> into <paramref name="targetOut"/> (resized/filled for the target skeleton).</summary>
    public void Retarget(LocalPose sourceLocal, LocalPose targetOut)
    {
        if (sourceLocal == null) throw new ArgumentNullException(nameof(sourceLocal));
        if (targetOut == null) throw new ArgumentNullException(nameof(targetOut));
        if (sourceLocal.JointCount != Source.JointCount) throw new ArgumentException("Source pose joint count does not match the source skeleton.", nameof(sourceLocal));
        targetOut.Resize(Target.JointCount);
        LocalToModelJob.Run(Source, sourceLocal, _sourceModel, false);
        int tn = Target.JointCount;
        var parents = Target.Parents;
        var rest = Target.RestPose;
        for (int j = 0; j < tn; j++)
        {
            int s = j < Map.TargetToSource.Length ? Map.TargetToSource[j] : -1;
            int p = parents[j];
            Quaternion modelRot;
            if (s >= 0 && s < Source.JointCount)
            {
                Quaternion srcDelta = (_sourceModel.Rotations[s] * _sourceRestModel.Rotations[s].Inverse()).normalized;
                modelRot = (srcDelta * _targetRestModel.Rotations[j]).normalized;
            }
            else
            {
                Quaternion parentModel = p >= 0 ? _targetModelRot[p] : Quaternion.identity;
                modelRot = (parentModel * rest.Rotations[j]).normalized;
            }
            _targetModelRot[j] = modelRot;
            targetOut.Rotations[j] = p >= 0 ? (_targetModelRot[p].Inverse() * modelRot).normalized : modelRot;

            Vector3 t = rest.Translations[j];
            if (s >= 0 && s < Source.JointCount)
            {
                Vector3 delta = sourceLocal.Translations[s] - Source.RestPose.Translations[s];
                t = t + delta * TranslationScale;
            }
            targetOut.Translations[j] = t;
            targetOut.Scales[j] = rest.Scales[j];
        }
    }
}
