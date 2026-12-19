namespace Orion.AnimationCore;

/// <summary>
/// Local-space skeleton pose: per-joint local translation / rotation / scale stored in flat, contiguous arrays.
/// Joint indices follow the <see cref="Skeleton"/> order. All jobs mutate caller-owned pose buffers so that buffer
/// allocation only happens once (no per-frame allocations in the runtime).
/// </summary>
public sealed class LocalPose
{
    public int JointCount { get; private set; }
    public Vector3[] Translations { get; private set; }
    public Quaternion[] Rotations { get; private set; }
    public Vector3[] Scales { get; private set; }

    public LocalPose(int jointCount = 0) => Resize(jointCount);

    public void Resize(int jointCount)
    {
        if (jointCount < 0) throw new ArgumentOutOfRangeException(nameof(jointCount));
        if (jointCount == JointCount && Translations != null) return;
        int old = JointCount;
        var t = new Vector3[jointCount];
        var r = new Quaternion[jointCount];
        var s = new Vector3[jointCount];
        int copy = Math.Min(old, jointCount);
        for (int i = 0; i < copy; i++) { t[i] = Translations[i]; r[i] = Rotations[i]; s[i] = Scales[i]; }
        for (int i = copy; i < jointCount; i++) { t[i] = Vector3.zero; r[i] = Quaternion.identity; s[i] = Vector3.one; }
        Translations = t; Rotations = r; Scales = s; JointCount = jointCount;
    }

    public void CopyFrom(LocalPose other)
    {
        if (other == null) throw new ArgumentNullException(nameof(other));
        Resize(other.JointCount);
        int n = other.JointCount;
        Array.Copy(other.Translations, Translations, n);
        Array.Copy(other.Rotations, Rotations, n);
        Array.Copy(other.Scales, Scales, n);
    }

    public void CopyFrom(Skeleton skeleton)
    {
        if (skeleton == null) throw new ArgumentNullException(nameof(skeleton));
        CopyFrom(skeleton.RestPose);
    }

    public void ResetToRest(Skeleton skeleton) => CopyFrom(skeleton.RestPose);

    public void SetIdentity()
    {
        for (int i = 0; i < JointCount; i++) { Translations[i] = Vector3.zero; Rotations[i] = Quaternion.identity; Scales[i] = Vector3.one; }
    }

    public LocalPose Clone()
    {
        var p = new LocalPose(JointCount);
        p.CopyFrom(this);
        return p;
    }
}

/// <summary>Model-space skeleton pose (positions / rotations / scales and optional TRS matrices of every joint).</summary>
public sealed class ModelPose
{
    public int JointCount { get; private set; }
    public Vector3[] Positions { get; private set; }
    public Quaternion[] Rotations { get; private set; }
    public Vector3[] Scales { get; private set; }
    public Matrix4x4[] Matrices { get; private set; }

    public ModelPose(int jointCount = 0) => Resize(jointCount);

    public void Resize(int jointCount)
    {
        if (jointCount < 0) throw new ArgumentOutOfRangeException(nameof(jointCount));
        if (jointCount == JointCount && Positions != null) return;
        int old = JointCount;
        var p = new Vector3[jointCount];
        var r = new Quaternion[jointCount];
        var s = new Vector3[jointCount];
        var m = new Matrix4x4[jointCount];
        int copy = Math.Min(old, jointCount);
        for (int i = 0; i < copy; i++) { p[i] = Positions[i]; r[i] = Rotations[i]; s[i] = Scales[i]; m[i] = Matrices[i]; }
        for (int i = copy; i < jointCount; i++) { p[i] = Vector3.zero; r[i] = Quaternion.identity; s[i] = Vector3.one; m[i] = Matrix4x4.identity; }
        Positions = p; Rotations = r; Scales = s; Matrices = m; JointCount = jointCount;
    }
}

/// <summary>
/// Computes model-space transforms from local-space pose using the skeleton parent topology (parents always precede
/// children, so a single linear pass suffices). Output matrices are TRS in model space, ready for GPU skinning or
/// attachment; IK jobs consume Positions/Rotations in the same model space.
/// </summary>
public static class LocalToModelJob
{
    public static void Run(Skeleton skeleton, LocalPose local, ModelPose output, bool computeMatrices = true)
    {
        if (skeleton == null) throw new ArgumentNullException(nameof(skeleton));
        if (local == null) throw new ArgumentNullException(nameof(local));
        if (output == null) throw new ArgumentNullException(nameof(output));
        int n = skeleton.JointCount;
        if (local.JointCount != n) throw new ArgumentException("Local pose joint count does not match the skeleton.", nameof(local));
        output.Resize(n);
        var parents = skeleton.Parents;
        var lT = local.Translations; var lR = local.Rotations; var lS = local.Scales;
        var mT = output.Positions; var mR = output.Rotations; var mS = output.Scales; var mM = output.Matrices;
        for (int j = 0; j < n; j++)
        {
            int p = parents[j];
            Vector3 lp = lT[j]; Quaternion lr = lR[j]; Vector3 ls = lS[j];
            Vector3 mp; Quaternion mr; Vector3 ms;
            if (p < 0)
            {
                mp = lp; mr = lr; ms = ls;
            }
            else
            {
                Vector3 pp = mT[p]; Quaternion pr = mR[p]; Vector3 ps = mS[p];
                mr = (pr * lr).normalized;
                ms = new Vector3(ps.x * ls.x, ps.y * ls.y, ps.z * ls.z);
                mp = pp + pr * new Vector3(lp.x * ps.x, lp.y * ps.y, lp.z * ps.z);
            }
            mT[j] = mp; mR[j] = mr; mS[j] = ms;
            if (computeMatrices) mM[j] = Matrix4x4.TRS(mp, mr, ms);
        }
    }
}

/// <summary>Converts a model-space pose (e.g. after IK jobs modified model rotations) back into local-space pose.</summary>
public static class ModelToLocalJob
{
    public static void Run(Skeleton skeleton, ModelPose model, LocalPose output)
    {
        if (skeleton == null) throw new ArgumentNullException(nameof(skeleton));
        if (model == null) throw new ArgumentNullException(nameof(model));
        if (output == null) throw new ArgumentNullException(nameof(output));
        int n = skeleton.JointCount;
        if (model.JointCount != n) throw new ArgumentException("Model pose joint count does not match the skeleton.", nameof(model));
        output.Resize(n);
        var parents = skeleton.Parents;
        var mT = model.Positions; var mR = model.Rotations; var mS = model.Scales;
        var lT = output.Translations; var lR = output.Rotations; var lS = output.Scales;
        for (int j = 0; j < n; j++)
        {
            int p = parents[j];
            if (p < 0)
            {
                lT[j] = mT[j]; lR[j] = mR[j]; lS[j] = mS[j];
                continue;
            }
            Quaternion pr = mR[p];
            Quaternion invParent = pr.Inverse();
            lR[j] = (invParent * mR[j]).normalized;
            Vector3 pp = mT[p]; Vector3 ps = mS[p];
            Vector3 diff = invParent * (mT[j] - pp);
            lT[j] = new Vector3(
                MathF.Abs(ps.x) > 1e-8f ? diff.x / ps.x : diff.x,
                MathF.Abs(ps.y) > 1e-8f ? diff.y / ps.y : diff.y,
                MathF.Abs(ps.z) > 1e-8f ? diff.z / ps.z : diff.z);
            Vector3 cs = mS[j];
            lS[j] = new Vector3(
                MathF.Abs(ps.x) > 1e-8f ? cs.x / ps.x : cs.x,
                MathF.Abs(ps.y) > 1e-8f ? cs.y / ps.y : cs.y,
                MathF.Abs(ps.z) > 1e-8f ? cs.z / ps.z : cs.z);
        }
    }
}
