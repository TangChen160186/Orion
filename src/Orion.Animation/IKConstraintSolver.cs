using Orion.AnimationCore;

namespace Orion.Animation;

/// <summary>
/// Applies IK / grounder / secondary-motion constraint components owned by an Animator GameObject to a sampled local
/// pose (skeleton model space): TwoBoneIKConstraint, LookAtIKConstraint, MultiBoneIKConstraint (FABRIK),
/// FootGrounderConstraint, SpringBoneConstraint and RagdollConstraint. Runs LocalToModelJob -> constraint jobs ->
/// ModelToLocalJob and copies the resulting channels back into the pose according to <c>writeFlags</c> (rotations for
/// every joint, translations/scales only where flagged). Target transforms are resolved through the owning scene.
/// </summary>
public static class IKConstraintSolver
{
    public static bool Apply(GameObject owner, SkeletalRig rig, LocalPose pose, byte[] writeFlags, ModelPose modelScratch, LocalPose localScratch, float dt = 1f / 60f)
    {
        if (owner == null || rig == null || pose == null || writeFlags == null || modelScratch == null || localScratch == null) return false;
        var comps = owner.Components;
        bool any = false;
        for (int i = 0; i < comps.Count; i++)
        {
            var c = comps[i];
            if (c.Enabled && (c is TwoBoneIKConstraint || c is LookAtIKConstraint || c is MultiBoneIKConstraint || c is FootGrounderConstraint || c is SpringBoneConstraint || c is RagdollConstraint)) { any = true; break; }
        }
        if (!any) return false;
        int n = rig.JointCount;
        if (pose.JointCount != n || writeFlags.Length < n) return false;

        rig.UpdateModelPose(pose, modelScratch);
        var scene = owner.Scene;
        for (int i = 0; i < comps.Count; i++)
        {
            var c = comps[i];
            if (!c.Enabled) continue;
            if (c is TwoBoneIKConstraint tb)
            {
                if (tb.Weight <= 0f) continue;
                if (!rig.ResolveTrackJoint(tb.RootJoint, out int rootJ) || !rig.ResolveTrackJoint(tb.MidJoint, out int midJ) || !rig.ResolveTrackJoint(tb.TipJoint, out int tipJ)) continue;
                if (rig.Skeleton.Parents[midJ] != rootJ || rig.Skeleton.Parents[tipJ] != midJ) continue;
                Vector3 target = ResolvePoint(rig, scene, tb.TargetPath, tb.TargetPosition, tb.TargetOffset);
                Vector3 pole = ResolvePoint(rig, scene, tb.PolePath, tb.PolePosition, tb.PoleOffset);
                var job = new TwoBoneIKJob { RootJoint = rootJ, MidJoint = midJ, TipJoint = tipJ, Target = target, Pole = pole, UsePole = tb.UsePole, Weight = tb.Weight };
                job.Run(rig.Skeleton, modelScratch);
                writeFlags[rootJ] |= SkeletalRig.FlagRotation;
                writeFlags[midJ] |= SkeletalRig.FlagRotation;
                writeFlags[tipJ] |= SkeletalRig.FlagRotation;
            }
            else if (c is LookAtIKConstraint la)
            {
                if (la.Weight <= 0f) continue;
                if (!rig.ResolveTrackJoint(la.Joint, out int joint)) continue;
                Vector3 target = ResolvePoint(rig, scene, la.TargetPath, la.TargetPosition, la.TargetOffset);
                Vector3 pole = ResolvePoint(rig, scene, la.PolePath, la.PolePosition, la.PoleOffset);
                var job = new AimIKJob
                {
                    Joint = joint, Target = target, ForwardAxis = la.ForwardAxis, UpAxis = la.UpAxis,
                    UsePole = la.UsePole, PolePosition = pole, Weight = la.Weight, MaxAngleDegrees = la.MaxAngleDegrees,
                };
                job.Run(rig.Skeleton, modelScratch);
                writeFlags[joint] |= SkeletalRig.FlagRotation;
            }
            else if (c is MultiBoneIKConstraint mb)
            {
                if (mb.Weight <= 0f) continue;
                if (!rig.ResolveTrackJoint(mb.RootJoint, out int rootJ) || !rig.ResolveTrackJoint(mb.TipJoint, out int tipJ) || rootJ == tipJ) continue;
                bool ancestor = false;
                for (int j = tipJ; j >= 0; j = rig.Skeleton.Parents[j]) if (j == rootJ) { ancestor = true; break; }
                if (!ancestor) continue;
                Vector3 target = ResolvePoint(rig, scene, mb.TargetPath, mb.TargetPosition, mb.TargetOffset);
                var job = new FabrikJob { RootJoint = rootJ, TipJoint = tipJ, Target = target, Iterations = mb.Iterations, Tolerance = mb.Tolerance, Weight = mb.Weight };
                job.Run(rig.Skeleton, modelScratch);
                for (int j = tipJ; j >= 0; j = rig.Skeleton.Parents[j])
                {
                    writeFlags[j] |= SkeletalRig.FlagRotation;
                    if (j == rootJ) break;
                }
            }
            else if (c is FootGrounderConstraint fg)
            {
                ApplyFootGrounder(fg, rig, scene, owner, modelScratch, writeFlags);
            }
            else if (c is SpringBoneConstraint sb)
            {
                ApplySpringBone(rig, modelScratch, writeFlags, sb, dt);
            }
            else if (c is RagdollConstraint rg)
            {
                ApplyRagdoll(rig, scene, owner, modelScratch, writeFlags, rg, dt);
            }
        }

        ModelToLocalJob.Run(rig.Skeleton, modelScratch, localScratch);
        for (int j = 0; j < n; j++)
        {
            pose.Rotations[j] = localScratch.Rotations[j];
            if ((writeFlags[j] & SkeletalRig.FlagTranslation) != 0) pose.Translations[j] = localScratch.Translations[j];
            if ((writeFlags[j] & SkeletalRig.FlagScale) != 0) pose.Scales[j] = localScratch.Scales[j];
        }
        return true;
    }

    static Vector3 ResolvePoint(SkeletalRig rig, Scene scene, string path, Vector3 modelFallback, Vector3 offset)
    {
        if (!string.IsNullOrEmpty(path) && scene != null)
        {
            var go = scene.Find(path);
            if (go != null && !go.IsDestroyed) return rig.Root.InverseTransformPoint(go.Transform.Position) + offset;
        }
        return modelFallback + offset;
    }

    struct GroundFoot
    {
        public bool Active;
        public int FootJ, MidJ, RootJ;
        public Vector3 TargetWorld;
        public Vector3 NormalModel;
        public Vector3 NormalWorld;
    }

    static void ApplyFootGrounder(FootGrounderConstraint fg, SkeletalRig rig, Scene scene, GameObject owner, ModelPose modelPose, byte[] writeFlags)
    {
        if (scene == null || fg.Weight <= 0f) return;
        float weight = Mathf.Clamp01(fg.Weight);
        Vector3 up = fg.WorldUp;
        if (up.sqrMagnitude < 1e-8f) up = Vector3.up;
        up = up.normalized;
        var feet = new GroundFoot[2];
        feet[0] = ComputeFoot(fg.LeftFootJoint, weight, fg, rig, scene, owner, modelPose, up);
        feet[1] = ComputeFoot(fg.RightFootJoint, weight, fg, rig, scene, owner, modelPose, up);

        // ---- pelvis lowering: when a grounded leg cannot reach its target, drop the hip subtree (up to MaxPelvisDrop).
        if (!string.IsNullOrEmpty(fg.HipJoint) && fg.MaxPelvisDrop > 0f && rig.ResolveTrackJoint(fg.HipJoint, out int hipJ)
            && (feet[0].Active || feet[1].Active))
        {
            float maxDrop = 0f;
            for (int f = 0; f < 2; f++)
            {
                if (!feet[f].Active) continue;
                Vector3 rootPosWorld = rig.Root.TransformPoint(modelPose.Positions[feet[f].RootJ]);
                Vector3 midPosWorld = rig.Root.TransformPoint(modelPose.Positions[feet[f].MidJ]);
                Vector3 tipPosWorld = rig.Root.TransformPoint(modelPose.Positions[feet[f].FootJ]);
                float legLen = (midPosWorld - rootPosWorld).magnitude + (tipPosWorld - midPosWorld).magnitude;
                float needed = (feet[f].TargetWorld - rootPosWorld).magnitude - legLen + 1e-3f;
                if (needed > maxDrop) maxDrop = needed;
            }
            float drop = Mathf.Min(maxDrop, fg.MaxPelvisDrop);
            if (drop > 1e-5f)
            {
                Vector3 hipModelOld = modelPose.Positions[hipJ];
                Vector3 hipWorld = rig.Root.TransformPoint(hipModelOld);
                Vector3 hipModelNew = rig.Root.InverseTransformPoint(hipWorld - up * drop);
                Vector3 modelOffset = hipModelNew - hipModelOld;
                for (int j = 0; j < rig.JointCount; j++)
                    if (j == hipJ || IsDescendant(rig.Skeleton, j, hipJ)) modelPose.Positions[j] = modelPose.Positions[j] + modelOffset;
                writeFlags[hipJ] |= SkeletalRig.FlagTranslation;
            }
        }

        // ---- leg IK + foot rotation alignment.
        for (int f = 0; f < 2; f++)
        {
            if (!feet[f].Active) continue;
            Vector3 targetModel = rig.Root.InverseTransformPoint(feet[f].TargetWorld);
            var job = new TwoBoneIKJob
            {
                RootJoint = feet[f].RootJ, MidJoint = feet[f].MidJ, TipJoint = feet[f].FootJ,
                Target = targetModel, UsePole = false, Weight = 1f,
            };
            job.Run(rig.Skeleton, modelPose);
            writeFlags[feet[f].RootJ] |= SkeletalRig.FlagRotation;
            writeFlags[feet[f].MidJ] |= SkeletalRig.FlagRotation;
            writeFlags[feet[f].FootJ] |= SkeletalRig.FlagRotation;

            float rw = Mathf.Clamp01(fg.FootRotationWeight);
            if (rw > 0f)
            {
                Vector3 upAxis = fg.FootUpAxis;
                if (upAxis.sqrMagnitude < 1e-8f) upAxis = Vector3.up;
                Quaternion rf = modelPose.Rotations[feet[f].FootJ];
                Vector3 curUp = rf * upAxis.normalized;
                Quaternion delta = FromTo(curUp, feet[f].NormalModel);
                Quaternion blended = rw >= 0.9999f ? delta : Quaternion.Slerp(Quaternion.identity, delta, rw);
                modelPose.Rotations[feet[f].FootJ] = (blended * rf).normalized;
                Vector3 fpos = modelPose.Positions[feet[f].FootJ];
                TwoBoneIKJob.PropagateToDescendants(rig.Skeleton, modelPose, feet[f].FootJ, blended, fpos, fpos);
            }
        }
    }

    static GroundFoot ComputeFoot(string footPath, float weight, FootGrounderConstraint fg, SkeletalRig rig, Scene scene, GameObject owner, ModelPose modelPose, Vector3 up)
    {
        var result = new GroundFoot();
        if (string.IsNullOrEmpty(footPath)) return result;
        if (!rig.ResolveTrackJoint(footPath, out int footJ)) return result;
        var parents = rig.Skeleton.Parents;
        int midJ = parents[footJ];
        if (midJ < 0) return result;
        int rootJ = parents[midJ];
        if (rootJ < 0) return result;
        Vector3 footWorld = rig.Root.TransformPoint(modelPose.Positions[footJ]);
        Vector3 rayOrigin = footWorld + up * fg.RayUp;
        if (!SceneRaycast.Raycast(scene, rayOrigin, -up, fg.RayLength, out var hit, owner, fg.LayerMask)) return result;
        Vector3 groundWorld = hit.Point + up * fg.FootOffset;
        // diff > 0: animated foot is above the ground point along WorldUp. Feet far above the ground (swing) are left alone.
        float diff = Vector3.Dot(footWorld - groundWorld, up);
        if (diff > fg.SnapDistance) return result;
        float correction = Mathf.Clamp(-diff, -fg.SnapDistance, fg.SnapDistance) * weight;
        if (MathF.Abs(correction) < 1e-6f) return result;
        result.Active = true;
        result.FootJ = footJ; result.MidJ = midJ; result.RootJ = rootJ;
        result.TargetWorld = footWorld + up * correction;
        result.NormalWorld = hit.Normal.sqrMagnitude > 1e-8f ? hit.Normal.normalized : up;
        result.NormalModel = rig.Root.WorldToLocalMatrix.MultiplyVector(result.NormalWorld).normalized;
        return result;
    }

    static void ApplySpringBone(SkeletalRig rig, ModelPose modelPose, byte[] writeFlags, SpringBoneConstraint sb, float dt)
    {
        float w = Mathf.Clamp01(sb.Weight);
        if (w <= 0f) { sb._valid = false; return; }
        if (dt <= 1e-6f) return;
        if (!rig.ResolveTrackJoint(sb.TipJoint, out int tipJ)) return;
        var parents = rig.Skeleton.Parents;
        int count = Math.Max(2, sb.BoneCount);
        var chain = new int[count];
        int cur = tipJ;
        for (int i = count - 1; i >= 0; i--)
        {
            if (cur < 0) return;
            chain[i] = cur;
            cur = parents[cur];
        }
        var targetWorld = new Vector3[count];
        for (int i = 0; i < count; i++) targetWorld[i] = rig.Root.TransformPoint(modelPose.Positions[chain[i]]);
        if (!sb._valid || sb._pos == null || sb._pos.Length != count)
        {
            sb._pos = (Vector3[])targetWorld.Clone();
            sb._prev = (Vector3[])targetWorld.Clone();
            sb._valid = true;
        }
        float step = Mathf.Clamp(dt, 1e-4f, 0.033f);
        float stiffness = Mathf.Clamp01(sb.Stiffness);
        float damping = Mathf.Clamp01(sb.Damping);
        Vector3 gdir = sb.GravityDirection.sqrMagnitude > 1e-8f ? sb.GravityDirection.normalized : new Vector3(0f, -1f, 0f);
        Vector3 gravity = gdir * (9.81f * sb.Gravity);
        var pos = sb._pos; var prev = sb._prev;
        var lengths = new float[count - 1];
        for (int i = 0; i < count - 1; i++) lengths[i] = (targetWorld[i + 1] - targetWorld[i]).magnitude;
        pos[0] = targetWorld[0]; prev[0] = targetWorld[0];
        for (int i = 1; i < count; i++)
        {
            Vector3 vel = (pos[i] - prev[i]) * damping;
            Vector3 np = pos[i] + vel + gravity * (step * step) + (targetWorld[i] - pos[i]) * stiffness;
            prev[i] = pos[i];
            pos[i] = np;
        }
        for (int it = 0; it < 2; it++)
        {
            pos[0] = targetWorld[0];
            for (int i = 1; i < count; i++)
            {
                Vector3 d = pos[i] - pos[i - 1];
                float m = d.magnitude;
                Vector3 dir = m > 1e-7f ? d / m : (targetWorld[i] - targetWorld[i - 1]).normalized;
                if (dir.sqrMagnitude < 1e-8f) dir = new Vector3(0f, -1f, 0f);
                pos[i] = pos[i - 1] + dir * lengths[i - 1];
            }
        }
        var simModel = new Vector3[count];
        for (int i = 0; i < count; i++) simModel[i] = rig.Root.InverseTransformPoint(pos[i]);

        // Align each chain segment with the simulated segment; propagate deltas so the model pose stays consistent.
        for (int i = 0; i < count - 1; i++)
        {
            int joint = chain[i];
            int child = chain[i + 1];
            Vector3 currentVec = modelPose.Positions[child] - modelPose.Positions[joint];
            Vector3 desiredVec = simModel[i + 1] - simModel[i];
            if (currentVec.sqrMagnitude < 1e-10f || desiredVec.sqrMagnitude < 1e-10f) continue;
            Quaternion delta = FromTo(currentVec, desiredVec);
            if (w < 0.9999f) delta = Quaternion.Slerp(Quaternion.identity, delta, w);
            poseRotateModel(rig.Skeleton, modelPose, joint, delta);
        }
        for (int i = 0; i < count; i++) writeFlags[chain[i]] |= SkeletalRig.FlagRotation;
    }

    static void poseRotateModel(Skeleton skeleton, ModelPose modelPose, int joint, Quaternion delta)
    {
        if (delta.Equals(Quaternion.identity)) return;
        modelPose.Rotations[joint] = (delta * modelPose.Rotations[joint]).normalized;
        Vector3 pivot = modelPose.Positions[joint];
        TwoBoneIKJob.PropagateToDescendants(skeleton, modelPose, joint, delta, pivot, pivot);
    }

    static void ApplyRagdoll(SkeletalRig rig, Scene scene, GameObject owner, ModelPose modelPose, byte[] writeFlags, RagdollConstraint rg, float dt)
    {
        float w = Mathf.Clamp01(rg.Blend);
        if (w <= 1e-4f) { rg._valid = false; return; }
        int rootJ = 0;
        if (!string.IsNullOrEmpty(rg.RootJoint) && !rig.ResolveTrackJoint(rg.RootJoint, out rootJ)) return;
        if (rootJ < 0 || rootJ >= rig.JointCount) return;
        var skeleton = rig.Skeleton;
        var parents = skeleton.Parents;
        var joints = new List<int>();
        for (int j = rootJ; j < rig.JointCount; j++)
            if (j == rootJ || IsDescendant(skeleton, j, rootJ)) joints.Add(j);
        int count = joints.Count;
        if (count == 0) return;

        if (!rg._valid || rg._joints == null || rg._joints.Length != count || rg._joints[0] != rootJ)
        {
            rg._joints = joints.ToArray();
            rg._parentIdx = new int[count];
            rg._pos = new Vector3[count];
            rg._prev = new Vector3[count];
            rg._lengths = new float[count];
            for (int i = 0; i < count; i++)
            {
                rg._pos[i] = rig.Root.TransformPoint(modelPose.Positions[rg._joints[i]]);
                rg._prev[i] = rg._pos[i];
            }
            for (int i = 0; i < count; i++)
            {
                int pj = parents[rg._joints[i]];
                int pi = -1;
                if (pj >= 0 && (pj == rootJ || IsDescendant(skeleton, pj, rootJ)))
                    for (int k = 0; k < count; k++) if (rg._joints[k] == pj) { pi = k; break; }
                rg._parentIdx[i] = pi;
                rg._lengths[i] = pi >= 0 ? (rg._pos[i] - rg._pos[pi]).magnitude : 0f;
            }
            rg._valid = true;
        }
        if (dt <= 1e-6f) return;
        float step = Mathf.Clamp(dt, 1e-4f, 0.033f);
        float damping = Mathf.Clamp01(rg.Damping);
        var pos = rg._pos; var prev = rg._prev; var lengths = rg._lengths; var parentIdx = rg._parentIdx;
        var jointsArr = rg._joints;
        float dt2 = step * step;
        for (int i = 0; i < count; i++)
        {
            Vector3 vel = (pos[i] - prev[i]) * damping;
            Vector3 np = pos[i] + vel + rg.Gravity * dt2;
            prev[i] = pos[i];
            pos[i] = np;
        }
        int iterations = Math.Max(1, rg.Iterations);
        for (int it = 0; it < iterations; it++)
        {
            if (rg.CollideGround && scene != null)
            {
                for (int i = 0; i < count; i++)
                {
                    if (!SceneRaycast.Raycast(scene, pos[i] + Vector3.up * rg.RayUp, Vector3.down, rg.RayLength, out var hit, owner, rg.LayerMask)) continue;
                    float floorY = hit.Point.y + rg.CollisionRadius;
                    if (pos[i].y < floorY)
                    {
                        pos[i].y = floorY;
                        if (prev[i].y < floorY) prev[i].y = floorY; // kill downward velocity at contact instead of bouncing
                        prev[i] = new Vector3(Mathf.Lerp(prev[i].x, pos[i].x, 0.5f), prev[i].y, Mathf.Lerp(prev[i].z, pos[i].z, 0.5f));
                    }
                }
            }
            for (int i = 0; i < count; i++)
            {
                int pi = parentIdx[i];
                if (pi < 0 || lengths[i] <= 1e-6f) continue;
                Vector3 d = pos[i] - pos[pi];
                float m = d.magnitude;
                if (m < 1e-6f) continue;
                float corr = (m - lengths[i]) / m;
                if (pi == 0)
                {
                    // Keep the subtree root heavier so the body hangs/drops from it instead of drifting with every limb.
                    pos[i] -= d * (corr * 0.75f);
                    pos[pi] += d * (corr * 0.25f);
                }
                else
                {
                    pos[i] -= d * (corr * 0.5f);
                    pos[pi] += d * (corr * 0.5f);
                }
            }
        }

        // ---- reconstruct rotations and blend with the animated pose
        var origPos = new Vector3[count];
        var origRot = new Quaternion[count];
        var simModel = new Vector3[count];
        var firstChild = new int[count];
        for (int i = 0; i < count; i++)
        {
            origPos[i] = modelPose.Positions[jointsArr[i]];
            origRot[i] = modelPose.Rotations[jointsArr[i]];
            simModel[i] = rig.Root.InverseTransformPoint(pos[i]);
            firstChild[i] = -1;
        }
        for (int i = 1; i < count; i++)
        {
            int pi = parentIdx[i];
            if (pi >= 0 && firstChild[pi] < 0) firstChild[pi] = i;
        }
        for (int i = 0; i < count; i++)
        {
            int ci = firstChild[i];
            Quaternion rot = origRot[i];
            if (ci >= 0)
            {
                Vector3 origOffset = origPos[ci] - origPos[i];
                Vector3 desired = simModel[ci] - simModel[i];
                if (origOffset.sqrMagnitude > 1e-10f && desired.sqrMagnitude > 1e-10f)
                {
                    Quaternion delta = FromTo(origOffset, desired);
                    Quaternion ragRot = (delta * origRot[i]).normalized;
                    rot = w >= 0.9999f ? ragRot : Quaternion.Slerp(origRot[i], ragRot, w);
                }
            }
            modelPose.Rotations[jointsArr[i]] = rot;
            writeFlags[jointsArr[i]] |= SkeletalRig.FlagRotation;
        }
        modelPose.Positions[jointsArr[0]] = Vector3.Lerp(origPos[0], simModel[0], w);
        writeFlags[jointsArr[0]] |= SkeletalRig.FlagTranslation;
    }

    static bool IsDescendant(Skeleton skeleton, int joint, int ancestor)
    {
        for (int p = skeleton.Parents[joint]; p >= 0; p = skeleton.Parents[p])
            if (p == ancestor) return true;
        return false;
    }

    static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        float f = from.magnitude, t = to.magnitude;
        if (f < 1e-8f || t < 1e-8f) return Quaternion.identity;
        from = from / f; to = to / t;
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
