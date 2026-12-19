using Orion;
using Orion.Animation;
using Orion.AnimationCore;

namespace Orion.AnimationCore.Tests;

internal static class RetargetTests
{
    static void Check(bool cond, string name) => Program._check(cond, name);
    static void Section(string name) => Console.WriteLine("== " + name + " ==");
    static float Dist(Vector3 a, Vector3 b) => (a - b).magnitude;

    static LocalPose MakeRest(int n, Vector3[] positions, Quaternion[] rotations)
    {
        var p = new LocalPose(n);
        for (int i = 0; i < n; i++) { p.Translations[i] = positions[i]; p.Rotations[i] = rotations[i]; p.Scales[i] = Vector3.one; }
        return p;
    }

    public static void Run()
    {
        Section("PoseRetargeter (core rest-delta retargeting)");
        var srcRest = MakeRest(3,
            new[] { Vector3.zero, new Vector3(0f, 1f, 0f), new Vector3(0.5f, 0f, 0f) },
            new[] { Quaternion.identity, Quaternion.identity, Quaternion.identity });
        var srcSkeleton = new Skeleton("Source", new[] { "Root", "Spine", "Arm" }, new[] { -1, 0, 1 }, srcRest);

        var dstRest = MakeRest(4,
            new[] { Vector3.zero, new Vector3(0f, 2f, 0f), new Vector3(0.8f, 0f, 0f), new Vector3(0f, 0.4f, 0f) },
            new[] { Quaternion.Euler(0f, 0f, 15f), Quaternion.Euler(20f, 0f, 0f), Quaternion.Euler(0f, 0f, -10f), Quaternion.Euler(10f, 0f, 0f) });
        var dstSkeleton = new Skeleton("Target", new[] { "Root", "Spine", "Arm", "Extra" }, new[] { -1, 0, 1, 1 }, dstRest);

        var map = SkeletonRetargetMap.BuildByName(srcSkeleton, dstSkeleton);
        Check(map.TargetToSource.Length == 4 && map.TargetToSource[0] == 0 && map.TargetToSource[1] == 1 && map.TargetToSource[2] == 2 && map.TargetToSource[3] == -1,
            "SkeletonRetargetMap maps joints by name and leaves unknown target joints unmapped");
        var overrideMap = SkeletonRetargetMap.BuildByName(srcSkeleton, dstSkeleton, new Dictionary<string, string> { { "Extra", "Arm" }, { "Arm", "Missing" } });
        Check(overrideMap.TargetToSource[3] == 2 && overrideMap.TargetToSource[2] == -1, "explicit bone overrides remap or clear individual target joints");

        var retargeter = new PoseRetargeter(srcSkeleton, dstSkeleton, map, null);
        var dstRestModel = new ModelPose(4); LocalToModelJob.Run(dstSkeleton, dstRest, dstRestModel, false);
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int j = 0; j < 4; j++) { minY = MathF.Min(minY, dstRestModel.Positions[j].y); maxY = MathF.Max(maxY, dstRestModel.Positions[j].y); }
        float expectedScale = maxY - minY; // source rest height extent is 1
        Check(MathF.Abs(retargeter.TranslationScale - expectedScale) < 1e-3f && expectedScale > 2f, $"auto translation scale = target/source rest height ({retargeter.TranslationScale:F3}, expected {expectedScale:F3})");

        var outRest = new LocalPose(4);
        retargeter.Retarget(srcRest, outRest);
        bool restOk = true;
        for (int j = 0; j < 4; j++)
            if (Dist(outRest.Translations[j], dstRest.Translations[j]) > 1e-4f || Quaternion.Angle(outRest.Rotations[j], dstRest.Rotations[j]) > 0.05f) restOk = false;
        Check(restOk, "retargeting the source rest pose reproduces the target rest pose exactly (even with different rest orientations)");

        var srcPose = new LocalPose(3);
        srcPose.CopyFrom(srcRest);
        srcPose.Rotations[0] = (Quaternion.Euler(0f, 35f, 0f) * srcRest.Rotations[0]).normalized;
        srcPose.Rotations[1] = (srcRest.Rotations[1] * Quaternion.Euler(25f, 0f, 0f)).normalized;
        srcPose.Rotations[2] = (srcRest.Rotations[2] * Quaternion.Euler(0f, 0f, 40f)).normalized;
        srcPose.Translations[0] = srcRest.Translations[0] + new Vector3(0.2f, 0.1f, 0f);
        srcPose.Translations[1] = srcRest.Translations[1] + new Vector3(0f, 0.3f, 0f);
        var outPose = new LocalPose(4);
        retargeter.Retarget(srcPose, outPose);

        var srcRestModel = new ModelPose(3); LocalToModelJob.Run(srcSkeleton, srcRest, srcRestModel, false);
        var srcPoseModel = new ModelPose(3); LocalToModelJob.Run(srcSkeleton, srcPose, srcPoseModel, false);
        var outModel = new ModelPose(4); LocalToModelJob.Run(dstSkeleton, outPose, outModel, false);
        bool rotOk = true;
        for (int j = 0; j < 3; j++)
        {
            var srcDelta = (srcPoseModel.Rotations[j] * srcRestModel.Rotations[j].Inverse()).normalized;
            var expected = (srcDelta * dstRestModel.Rotations[j]).normalized;
            if (Quaternion.Angle(outModel.Rotations[j], expected) > 0.15f) rotOk = false;
        }
        var extraExpectedLocal = dstRest.Rotations[3];
        // Extra is unmapped: local rotation keeps rest; its model rotation follows the retargeted parent (Spine).
        bool extraOk = Quaternion.Angle(outPose.Rotations[3], extraExpectedLocal) < 0.05f && Quaternion.Angle(outModel.Rotations[3], (outModel.Rotations[1] * extraExpectedLocal).normalized) < 0.1f;
        Check(rotOk && extraOk, "model-space rotation deltas are transferred relative to each skeleton's rest pose; unmapped joints keep rest local rotation");

        bool transOk = Dist(outPose.Translations[0], dstRest.Translations[0] + new Vector3(0.2f, 0.1f, 0f) * expectedScale) < 2e-3f
            && Dist(outPose.Translations[1], dstRest.Translations[1] + new Vector3(0f, 0.3f, 0f) * expectedScale) < 2e-3f
            && Dist(outPose.Translations[2], dstRest.Translations[2]) < 1e-4f
            && Dist(outPose.Translations[3], dstRest.Translations[3]) < 1e-4f;
        Check(transOk, "translation deltas from the rest pose are scaled by TranslationScale, untouched joints keep rest offsets");
        var custom = new PoseRetargeter(srcSkeleton, dstSkeleton, map, 2f);
        Check(MathF.Abs(custom.TranslationScale - 2f) < 1e-6f, "explicit translation scale overrides the automatic height ratio");

        Section("SkeletalRetargeter.RetargetClip (engine clip baking)");
        var (sScene, sRig, _, _, _) = BuildActor("Source", 1.0f, 0.4f, 0.4f);
        var (tScene, tRig, targetActor, targetRoot, targetArm) = BuildActor("Target", 1.5f, 0.6f, 0.6f);
        var clip = new AnimationClipData { Name = "ArmSwing", SampleRate = 30f, Loop = true };
        var rootTrack = new SkeletonTrack { Path = "RootNode", Target = SkeletonTrackTarget.Translation, Interpolation = SkeletonInterpolation.Linear };
        rootTrack.Times.Add(0f); rootTrack.Values.Add(new Vector4(0f, 1f, 0f, 0f));
        rootTrack.Times.Add(1f); rootTrack.Values.Add(new Vector4(0f, 1.2f, 0f, 0f));
        clip.SkeletonTracks.Add(rootTrack);
        var armTrack = new SkeletonTrack { Path = "RootNode/Arm", Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
        var qEnd = Quaternion.Euler(0f, 0f, 60f);
        armTrack.Times.Add(0f); armTrack.Values.Add(new Vector4(0f, 0f, 0f, 1f));
        armTrack.Times.Add(1f); armTrack.Values.Add(new Vector4(qEnd.x, qEnd.y, qEnd.z, qEnd.w));
        clip.SkeletonTracks.Add(armTrack);
        clip.Events.Add(new AnimationClipEvent(0.5f, "hit"));

        var retargeted = SkeletalRetargeter.RetargetClip(clip, sRig, tRig, null, 30f, null, "ArmSwing_Target");
        bool clipOk = retargeted != null && retargeted.HasSkeletonTracks && retargeted.Name == "ArmSwing_Target" && retargeted.Loop
            && retargeted.Events.Count == 1 && retargeted.Events[0].Name == "hit" && MathF.Abs(retargeted.Length - 1f) < 0.02f;
        bool pathsOk = clipOk && retargeted.SkeletonTracks.TrueForAll(t => t.Path == "RootNode" || t.Path == "RootNode/Arm" || t.Path == "RootNode/Arm/Hand") && retargeted.SkeletonTracks.Exists(t => t.Target == SkeletonTrackTarget.Translation);
        Check(clipOk && pathsOk, $"RetargetClip bakes target skeleton tracks (paths, events, length {retargeted?.Length:F2}s, {retargeted?.SkeletonTracks.Count} tracks)");

        var targetAnimator = targetActor.AddComponent<Animator>(); targetAnimator.PlayOnAwake = false;
        var rt = new AnimatorRuntime { Component = targetAnimator, Clip = retargeted, Playing = false };
        rt.Sample(0.5f);
        float midRootY = targetRoot.LocalPosition.y;
        float midArmAngle = Quaternion.Angle(Quaternion.identity, targetArm.LocalRotation);
        rt.Sample(1.0f);
        float endRootY = targetRoot.LocalPosition.y;
        float endArmAngle = Quaternion.Angle(Quaternion.identity, targetArm.LocalRotation);
        // source delta 0.1 at half and 0.2 at end, scale = 1.2 / 0.8 = 1.5 -> +0.15 / +0.30
        Check(MathF.Abs(midRootY - 1.65f) < 0.02f && MathF.Abs(midArmAngle - 30f) < 1.5f,
            $"retargeted clip plays on the target model with scaled root motion and half-weight rotation (root y {midRootY:F3}, arm {midArmAngle:F1} deg at t=0.5)");
        Check(MathF.Abs(endRootY - 1.80f) < 0.02f && MathF.Abs(endArmAngle - 60f) < 1.5f,
            $"retargeted clip end pose matches source deltas on target proportions (root y {endRootY:F3}, arm {endArmAngle:F1} deg at t=1.0)");
        _ = sScene; _ = tScene;
    }

    static (Scene scene, SkeletalRig rig, GameObject actor, Transform root, Transform arm) BuildActor(string name, float rootY, float armY, float handY)
    {
        var scene = new Scene();
        var actor = scene.CreateGameObject(name);
        var skel = scene.CreateGameObject("Skeleton", actor.Transform).Transform;
        var root = scene.CreateGameObject("RootNode", skel).Transform; root.LocalPosition = new Vector3(0f, rootY, 0f);
        var arm = scene.CreateGameObject("Arm", root).Transform; arm.LocalPosition = new Vector3(0f, armY, 0f);
        scene.CreateGameObject("Hand", arm).Transform.LocalPosition = new Vector3(0f, handY, 0f);
        return (scene, SkeletalRig.Build(actor.Transform), actor, root, arm);
    }
}
