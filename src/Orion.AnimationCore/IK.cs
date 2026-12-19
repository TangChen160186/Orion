namespace Orion.AnimationCore;

/// <summary>
/// Analytic two-bone IK (ozz-animation's TwoBoneIKJob equivalent) for foot / hand placement.
/// The chain must be direct: MidJoint is a child of RootJoint and TipJoint is a child of MidJoint.
/// Inputs and outputs are model-space rotations in <see cref="ModelPose"/>; run <see cref="LocalToModelJob"/> first and
/// <see cref="ModelToLocalJob"/> afterwards to obtain the local pose for skinning / transforms.
/// Target and Pole are model-space positions (Pole is the point the elbow/knee should bend toward). Weight blends the
/// effective target from the current tip position toward Target, so the chain keeps its lengths and stays smooth.
/// </summary>
public struct TwoBoneIKJob
{
    public int RootJoint;
    public int MidJoint;
    public int TipJoint;
    public Vector3 Target;
    public Vector3 Pole;
    public bool UsePole;
    public float Weight;

    public void Run(Skeleton skeleton, ModelPose pose)
    {
        if (skeleton == null) throw new ArgumentNullException(nameof(skeleton));
        if (pose == null) throw new ArgumentNullException(nameof(pose));
        ValidateJoint(skeleton, RootJoint, nameof(RootJoint));
        ValidateJoint(skeleton, MidJoint, nameof(MidJoint));
        ValidateJoint(skeleton, TipJoint, nameof(TipJoint));
        if (skeleton.Parents[MidJoint] != RootJoint || skeleton.Parents[TipJoint] != MidJoint)
            throw new ArgumentException("TwoBoneIKJob requires a direct Root -> Mid -> Tip parent chain.");
        float w = Mathf.Clamp01(Weight);
        if (w <= 0f) return;

        Vector3 a = pose.Positions[RootJoint], b = pose.Positions[MidJoint], c = pose.Positions[TipJoint];
        float l1 = (b - a).magnitude, l2 = (c - b).magnitude;
        if (l1 < 1e-5f || l2 < 1e-5f) return;

        Vector3 effectiveTarget = w >= 1f ? Target : Vector3.Lerp(c, Target, w);
        Vector3 toTarget = effectiveTarget - a;
        float dist = toTarget.magnitude;
        Vector3 dir;
        if (dist < 1e-5f)
        {
            Vector3 fb = c - a;
            if (fb.sqrMagnitude < 1e-10f) fb = b - a;
            if (fb.sqrMagnitude < 1e-10f) fb = Vector3.forward;
            dir = fb.normalized;
            dist = 1e-5f;
        }
        else dir = toTarget / dist;

        float minReach = MathF.Abs(l1 - l2) + 1e-4f;
        float maxReach = l1 + l2 - 1e-4f;
        if (maxReach <= minReach) maxReach = minReach + 1e-5f;
        float d = Mathf.Clamp(dist, minReach, maxReach);

        Vector3 poleRef = UsePole ? Pole - a : b - a;
        Vector3 bend = poleRef - dir * Vector3.Dot(poleRef, dir);
        if (bend.sqrMagnitude < 1e-10f)
        {
            Vector3 cur = (b - a) - dir * Vector3.Dot(b - a, dir);
            bend = cur;
            if (bend.sqrMagnitude < 1e-10f)
            {
                Vector3 axis = MathF.Abs(dir.y) < 0.99f ? Vector3.up : Vector3.right;
                bend = Vector3.Cross(dir, axis);
            }
        }
        Vector3 bendDir = bend.normalized;
        float cosA = Mathf.Clamp((l1 * l1 + d * d - l2 * l2) / (2f * l1 * d), -1f, 1f);
        float sinA = MathF.Sqrt(MathF.Max(0f, 1f - cosA * cosA));
        Vector3 newB = a + dir * (l1 * cosA) + bendDir * (l1 * sinA);
        Vector3 desiredTip = a + dir * d;

        Quaternion rootRot = pose.Rotations[RootJoint];
        Quaternion midRot = pose.Rotations[MidJoint];
        Quaternion tipRot = pose.Rotations[TipJoint];
        Quaternion dRoot = Quaternion.FromToRotation(b - a, newB - a);
        Vector3 lowerAfterRoot = dRoot * (c - b);
        Vector3 lowerDesired = desiredTip - newB;
        Quaternion dMid = Quaternion.FromToRotation(lowerAfterRoot, lowerDesired);

        pose.Rotations[RootJoint] = (dRoot * rootRot).normalized;
        pose.Rotations[MidJoint] = (dMid * dRoot * midRot).normalized;
        // The tip keeps its local rotation relative to the mid joint, so it follows the solved chain rigidly.
        Quaternion chainDelta = (dMid * dRoot).normalized;
        pose.Rotations[TipJoint] = (chainDelta * tipRot).normalized;
        pose.Positions[MidJoint] = newB;
        pose.Positions[TipJoint] = desiredTip;
        // Anything attached below the tip (toes, props...) follows the solved chain rigidly.
        PropagateToDescendants(skeleton, pose, TipJoint, chainDelta, c, desiredTip);
    }

    /// <summary>Rigidly rotates all descendants of <paramref name="joint"/> in model space by <paramref name="delta"/> around the joint pivot.</summary>
    public static void PropagateToDescendants(Skeleton skeleton, ModelPose pose, int joint, Quaternion delta, Vector3 pivotOld, Vector3 pivotNew)
    {
        if (delta.Equals(Quaternion.identity)) return;
        int n = skeleton.JointCount;
        var parents = skeleton.Parents;
        for (int k = joint + 1; k < n; k++)
        {
            int p = parents[k];
            bool descendant = false;
            while (p >= 0)
            {
                if (p == joint) { descendant = true; break; }
                p = parents[p];
            }
            if (!descendant) continue;
            pose.Rotations[k] = (delta * pose.Rotations[k]).normalized;
            pose.Positions[k] = pivotNew + delta * (pose.Positions[k] - pivotOld);
        }
    }

    internal static void ValidateJoint(Skeleton skeleton, int joint, string paramName)
    {
        if ((uint)joint >= (uint)skeleton.JointCount) throw new ArgumentOutOfRangeException(paramName, $"Joint index {joint} is outside the skeleton (count {skeleton.JointCount}).");
    }
}

/// <summary>
/// Aim / look-at IK (ozz-animation's AimIKJob / LookAtIKJob equivalent): rotates one joint (head, weapon, camera...)
/// so that its local <see cref="ForwardAxis"/> points at a model-space target.
/// Without a pole the joint keeps its current roll (minimal FromTo rotation). With <see cref="UsePole"/> the local
/// <see cref="UpAxis"/> is twisted toward <see cref="PolePosition"/> as well, which removes roll drift (weapon aim).
/// </summary>
public struct AimIKJob
{
    public int Joint;
    public Vector3 Target;
    public Vector3 ForwardAxis;
    public Vector3 UpAxis;
    public bool UsePole;
    public Vector3 PolePosition;
    public float Weight;
    /// <summary>Maximum rotation applied, in degrees. &lt;= 0 means unlimited.</summary>
    public float MaxAngleDegrees;

    public void Run(Skeleton skeleton, ModelPose pose)
    {
        if (skeleton == null) throw new ArgumentNullException(nameof(skeleton));
        if (pose == null) throw new ArgumentNullException(nameof(pose));
        TwoBoneIKJob.ValidateJoint(skeleton, Joint, nameof(Joint));
        float w = Mathf.Clamp01(Weight);
        if (w <= 0f) return;

        Vector3 pos = pose.Positions[Joint];
        Vector3 toTarget = Target - pos;
        if (toTarget.sqrMagnitude < 1e-12f) return;
        Vector3 desiredForward = toTarget.normalized;
        Quaternion current = pose.Rotations[Joint];

        Vector3 fLocal = ForwardAxis.normalized;
        if (fLocal.sqrMagnitude < 1e-10f) return;

        Quaternion desired;
        if (UsePole)
        {
            Vector3 upRaw = UpAxis - fLocal * Vector3.Dot(UpAxis, fLocal);
            if (upRaw.sqrMagnitude < 1e-10f) return;
            Vector3 uLocal = upRaw.normalized;
            Vector3 rLocal = Vector3.Cross(uLocal, fLocal).normalized;
            Vector3 toPole = PolePosition - pos;
            Vector3 upDesired = toPole - desiredForward * Vector3.Dot(toPole, desiredForward);
            if (upDesired.sqrMagnitude < 1e-10f)
            {
                Vector3 curUp = current * uLocal;
                upDesired = curUp - desiredForward * Vector3.Dot(curUp, desiredForward);
                if (upDesired.sqrMagnitude < 1e-10f) return;
            }
            Vector3 uWorld = upDesired.normalized;
            Vector3 rWorld = Vector3.Cross(uWorld, desiredForward).normalized;
            Quaternion worldBasis = Quaternion.FromRotationMatrix(rWorld, uWorld, desiredForward);
            Quaternion localBasis = Quaternion.FromRotationMatrix(rLocal, uLocal, fLocal);
            desired = (worldBasis * localBasis.Inverse()).normalized;
        }
        else
        {
            Vector3 curFwd = current * fLocal;
            if (curFwd.sqrMagnitude < 1e-10f) return;
            desired = (Quaternion.FromToRotation(curFwd, desiredForward) * current).normalized;
        }

        if (MaxAngleDegrees > 0f)
        {
            float angle = Quaternion.Angle(current, desired);
            if (angle > MaxAngleDegrees && angle > 1e-5f)
                desired = Quaternion.Slerp(current, desired, MaxAngleDegrees / angle);
        }
        Quaternion newRot = w >= 1f ? desired : Quaternion.Slerp(current, desired, w);
        pose.Rotations[Joint] = newRot;
        // Descendants follow the rotated joint so the model-space pose stays consistent for ModelToLocalJob.
        Quaternion applied = (newRot * current.Inverse()).normalized;
        TwoBoneIKJob.PropagateToDescendants(skeleton, pose, Joint, applied, pos, pos);
    }
}

/// <summary>Convenience wrapper around <see cref="AimIKJob"/> without roll control (head look-at, camera track).</summary>
public struct LookAtIKJob
{
    public int Joint;
    public Vector3 Target;
    public Vector3 ForwardAxis;
    public float Weight;
    public float MaxAngleDegrees;

    public void Run(Skeleton skeleton, ModelPose pose)
    {
        var job = new AimIKJob
        {
            Joint = Joint,
            Target = Target,
            ForwardAxis = ForwardAxis,
            Weight = Weight,
            MaxAngleDegrees = MaxAngleDegrees,
        };
        job.Run(skeleton, pose);
    }
}

/// <summary>
/// FABRIK (Forward And Backward Reaching IK) for chains of arbitrary length: RootJoint and TipJoint must be ancestor /
/// descendant (the chain is derived by walking parents from TipJoint up to RootJoint). Preserves segment lengths; when
/// the target is out of reach the chain extends straight toward it; Weight blends between the current pose and the solved
/// chain, and all solved rotations are propagated to descendants so the model-space pose stays consistent.
/// </summary>
public struct FabrikJob
{
    public int RootJoint;
    public int TipJoint;
    public Vector3 Target;
    public int Iterations;
    public float Tolerance;
    public float Weight;

    public void Run(Skeleton skeleton, ModelPose pose)
    {
        if (skeleton == null) throw new ArgumentNullException(nameof(skeleton));
        if (pose == null) throw new ArgumentNullException(nameof(pose));
        TwoBoneIKJob.ValidateJoint(skeleton, RootJoint, nameof(RootJoint));
        TwoBoneIKJob.ValidateJoint(skeleton, TipJoint, nameof(TipJoint));
        float w = Mathf.Clamp01(Weight);
        if (w <= 0f) return;

        // Build the chain root -> ... -> tip by walking parents upward.
        var chain = new System.Collections.Generic.List<int>();
        int cur = TipJoint;
        int guard = 0;
        while (cur >= 0 && guard++ <= skeleton.JointCount)
        {
            chain.Add(cur);
            if (cur == RootJoint) break;
            cur = skeleton.Parents[cur];
        }
        if (chain.Count < 2 || chain[^1] != RootJoint) throw new ArgumentException("FabrikJob requires RootJoint to be an ancestor of TipJoint.");
        chain.Reverse();
        int n = chain.Count;

        var orig = new Vector3[n];
        var p = new Vector3[n];
        var lengths = new float[n - 1];
        for (int i = 0; i < n; i++) { orig[i] = pose.Positions[chain[i]]; p[i] = orig[i]; }
        float total = 0f;
        for (int i = 0; i < n - 1; i++)
        {
            lengths[i] = (p[i + 1] - p[i]).magnitude;
            total += lengths[i];
        }
        if (total < 1e-5f) return;

        Vector3 root = p[0];
        Vector3 toTarget = Target - root;
        float dist = toTarget.magnitude;
        Vector3 target = Target;
        if (dist > total)
        {
            Vector3 dir = dist > 1e-6f ? toTarget / dist : (p[n - 1] - root).normalized;
            target = root + dir * (total - 1e-4f);
        }
        else if (dist < 1e-6f)
        {
            target = root;
        }

        int iterations = System.Math.Max(1, Iterations <= 0 ? 12 : Iterations);
        float tol = Tolerance <= 0f ? 1e-3f : Tolerance;
        for (int it = 0; it < iterations; it++)
        {
            if ((p[n - 1] - target).sqrMagnitude <= tol * tol) break;
            // Backward pass: tip to target, walk toward the root keeping segment lengths.
            p[n - 1] = target;
            for (int i = n - 2; i >= 0; i--)
            {
                Vector3 d = p[i] - p[i + 1];
                float m = d.magnitude;
                if (m < 1e-8f) d = p[i] - target; // degenerate fallback
                m = d.magnitude;
                Vector3 dir = m > 1e-8f ? d / m : new Vector3(0f, 1f, 0f);
                p[i] = p[i + 1] + dir * lengths[i];
            }
            // Forward pass: root back to its original position.
            p[0] = root;
            for (int i = 0; i < n - 1; i++)
            {
                Vector3 d = p[i + 1] - p[i];
                float m = d.magnitude;
                Vector3 dir = m > 1e-8f ? d / m : new Vector3(0f, 1f, 0f);
                p[i + 1] = p[i] + dir * lengths[i];
            }
        }

        if (w < 1f)
        {
            for (int i = 0; i < n; i++) p[i] = Vector3.Lerp(orig[i], p[i], w);
            p[0] = root;
        }

        // Rotate each chain joint (root .. parent of tip) so its segment points at the solved next joint.
        for (int i = 0; i < n - 1; i++)
        {
            int joint = chain[i];
            int child = chain[i + 1];
            Vector3 currentVec = pose.Positions[child] - pose.Positions[joint];
            Vector3 desiredVec = p[i + 1] - p[i];
            if (currentVec.sqrMagnitude < 1e-10f || desiredVec.sqrMagnitude < 1e-10f) continue;
            Quaternion delta = FromTo(currentVec.normalized, desiredVec.normalized);
            Quaternion newRot = (delta * pose.Rotations[joint]).normalized;
            pose.Rotations[joint] = newRot;
            Vector3 pivot = pose.Positions[joint];
            TwoBoneIKJob.PropagateToDescendants(skeleton, pose, joint, delta, pivot, pivot);
        }
    }

    static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        float d = Mathf.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (d > 0.999999f) return Quaternion.identity;
        if (d < -0.999999f)
        {
            Vector3 axis = Vector3.Cross(Vector3.up, from);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(Vector3.right, from);
            if (axis.sqrMagnitude < 1e-8f) axis = new Vector3(0f, 0f, 1f);
            return Quaternion.AngleAxis(180f, axis.normalized);
        }
        Vector3 c = Vector3.Cross(from, to);
        return new Quaternion(c.x, c.y, c.z, 1f + d).normalized;
    }
}
