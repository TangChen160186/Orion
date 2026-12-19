namespace Orion.AnimationCore;

public enum BlendMode
{
    /// <summary>Blend toward the layer pose (lerp positions/scales, shortest-path slerp rotations).</summary>
    Override,
    /// <summary>Apply a delta pose: positions add, rotations multiply by slerp(identity, delta, w), scales multiply.</summary>
    Additive,
}

public struct BlendLayer
{
    public LocalPose Pose;
    public float Weight;
    /// <summary>Optional per-joint weights (avatar mask), length == joint count. Null blends the whole skeleton.</summary>
    public float[] JointWeights;
    public BlendMode Mode;
}

/// <summary>
/// Pose blending primitives operating in local space. Every operation is in-place on a caller-owned pose; no allocations.
/// Weight semantics follow ozz-animation: weights are per layer/joint in [0,1]; use <see cref="MixNormalized"/> when
/// combining several clips whose weights must sum to one (crossfade, blend trees).
/// </summary>
public static class PoseBlender
{
    /// <summary>output = blend(output, source, weight) per joint: lerp position/scale, shortest-path slerp rotation.</summary>
    public static void Blend(LocalPose output, LocalPose source, float weight, float[] jointWeights = null)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (output.JointCount != source.JointCount) throw new ArgumentException("Pose joint counts differ.", nameof(source));
        if (weight <= 0f) return;
        if (weight > 1f) weight = 1f;
        int n = output.JointCount;
        if (jointWeights != null && jointWeights.Length < n) throw new ArgumentException("Joint weight mask is shorter than the pose.", nameof(jointWeights));
        var oT = output.Translations; var oR = output.Rotations; var oS = output.Scales;
        var sT = source.Translations; var sR = source.Rotations; var sS = source.Scales;
        for (int j = 0; j < n; j++)
        {
            float w = jointWeights != null ? weight * Mathf.Clamp01(jointWeights[j]) : weight;
            if (w <= 0f) continue;
            if (w >= 1f)
            {
                oT[j] = sT[j]; oR[j] = sR[j]; oS[j] = sS[j];
                continue;
            }
            Vector3 a = oT[j], b = sT[j];
            oT[j] = new Vector3(a.x + (b.x - a.x) * w, a.y + (b.y - a.y) * w, a.z + (b.z - a.z) * w);
            oR[j] = Quaternion.Slerp(oR[j], sR[j], w);
            Vector3 sa = oS[j], sb = sS[j];
            oS[j] = new Vector3(sa.x + (sb.x - sa.x) * w, sa.y + (sb.y - sa.y) * w, sa.z + (sb.z - sa.z) * w);
        }
    }

    /// <summary>Adds an additive delta pose on top of output: pos += delta*w, rot *= slerp(identity, delta, w), scale *= lerp(1, delta, w).</summary>
    public static void Add(LocalPose output, LocalPose delta, float weight, float[] jointWeights = null)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (delta == null) throw new ArgumentNullException(nameof(delta));
        if (output.JointCount != delta.JointCount) throw new ArgumentException("Pose joint counts differ.", nameof(delta));
        if (weight <= 0f) return;
        if (weight > 1f) weight = 1f;
        int n = output.JointCount;
        if (jointWeights != null && jointWeights.Length < n) throw new ArgumentException("Joint weight mask is shorter than the pose.", nameof(jointWeights));
        var oT = output.Translations; var oR = output.Rotations; var oS = output.Scales;
        var dT = delta.Translations; var dR = delta.Rotations; var dS = delta.Scales;
        for (int j = 0; j < n; j++)
        {
            float w = jointWeights != null ? weight * Mathf.Clamp01(jointWeights[j]) : weight;
            if (w <= 0f) continue;
            Vector3 t = oT[j], dt = dT[j];
            oT[j] = new Vector3(t.x + dt.x * w, t.y + dt.y * w, t.z + dt.z * w);
            oR[j] = (oR[j] * (w >= 1f ? dR[j] : Quaternion.Slerp(Quaternion.identity, dR[j], w))).normalized;
            Vector3 s = oS[j], ds = dS[j];
            oS[j] = new Vector3(s.x * (1f + (ds.x - 1f) * w), s.y * (1f + (ds.y - 1f) * w), s.z * (1f + (ds.z - 1f) * w));
        }
    }

    /// <summary>Builds the additive delta pose of <paramref name="full"/> relative to <paramref name="reference"/>.</summary>
    public static void MakeAdditive(LocalPose delta, LocalPose reference, LocalPose full)
    {
        if (delta == null) throw new ArgumentNullException(nameof(delta));
        if (reference == null) throw new ArgumentNullException(nameof(reference));
        if (full == null) throw new ArgumentNullException(nameof(full));
        int n = reference.JointCount;
        if (full.JointCount != n) throw new ArgumentException("Pose joint counts differ.", nameof(full));
        delta.Resize(n);
        for (int j = 0; j < n; j++)
        {
            delta.Translations[j] = full.Translations[j] - reference.Translations[j];
            delta.Rotations[j] = (reference.Rotations[j].Inverse() * full.Rotations[j]).normalized;
            Vector3 rs = reference.Scales[j], fs = full.Scales[j];
            delta.Scales[j] = new Vector3(
                MathF.Abs(rs.x) > 1e-8f ? fs.x / rs.x : fs.x,
                MathF.Abs(rs.y) > 1e-8f ? fs.y / rs.y : fs.y,
                MathF.Abs(rs.z) > 1e-8f ? fs.z / rs.z : fs.z);
        }
    }

    /// <summary>
    /// Mixes poses with weights normalized to sum to one (crossfade, blend trees). Uses sequential cumulative-weight
    /// blending: with two poses this is exactly Blend(A, B, wB / (wA + wB)); with N poses each pose contributes in
    /// proportion to its weight. Non-positive weights are skipped; output is unchanged when no weight is positive.
    /// </summary>
    public static void MixNormalized(LocalPose output, ReadOnlySpan<LocalPose> poses, ReadOnlySpan<float> weights)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (poses.Length != weights.Length) throw new ArgumentException("poses and weights must have the same length.");
        bool started = false;
        float accumulated = 0f;
        for (int i = 0; i < poses.Length; i++)
        {
            var p = poses[i];
            float w = weights[i];
            if (p == null || w <= 0f) continue;
            if (!started)
            {
                output.CopyFrom(p);
                accumulated = w;
                started = true;
                continue;
            }
            float t = w / (accumulated + w);
            Blend(output, p, t);
            accumulated += w;
        }
    }

    /// <summary>
    /// Evaluates a layer stack: the first positive override layer establishes the base pose, later override layers blend
    /// toward their pose (optionally masked) and additive layers add their delta pose on top.
    /// </summary>
    public static void BlendLayers(LocalPose output, IReadOnlyList<BlendLayer> layers)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (layers == null) throw new ArgumentNullException(nameof(layers));
        bool hasBase = false;
        for (int i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            if (layer.Pose == null) continue;
            if (layer.Weight <= 0f) continue;
            if (layer.Mode == BlendMode.Additive)
            {
                Add(output, layer.Pose, layer.Weight, layer.JointWeights);
                continue;
            }
            if (!hasBase)
            {
                output.CopyFrom(layer.Pose);
                hasBase = true;
            }
            else Blend(output, layer.Pose, layer.Weight, layer.JointWeights);
        }
    }
}
