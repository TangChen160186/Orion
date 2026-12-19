using Orion;
using Orion.Animation;
using Orion.AnimationCore;

namespace Orion.AnimationCore.Tests;

internal static class MotionMatchingTests
{
    static void Check(bool cond, string name) => Program._check(cond, name);
    static void Section(string name) => Console.WriteLine("== " + name + " ==");

    static AnimationClipData MakeClip(string name, Vector3 rootEnd, float legSwingDeg, float phase = 0f)
    {
        var clip = new AnimationClipData { Name = name, SampleRate = 30f, Loop = true };
        var rt = new SkeletonTrack { Path = "RootNode", Target = SkeletonTrackTarget.Translation, Interpolation = SkeletonInterpolation.Linear };
        Vector3 rootRest = new(0f, 1f, 0f);
        rt.Times.Add(0f); rt.Values.Add(new Vector4(rootRest.x, rootRest.y, rootRest.z, 0f));
        rt.Times.Add(1f); rt.Values.Add(new Vector4(rootEnd.x, rootEnd.y, rootEnd.z, 0f));
        clip.SkeletonTracks.Add(rt);
        // Oscillating leg swing so every frame has a distinct pose feature (and clips differ in pose & trajectory).
        var rot = new SkeletonTrack { Path = "RootNode/Leg", Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
        for (int i = 0; i <= 8; i++)
        {
            float t = i / 8f;
            float yaw = legSwingDeg * MathF.Sin(t * MathF.PI * 2f + phase);
            var q = Quaternion.AngleAxis(yaw, Vector3.forward);
            rot.Times.Add(t); rot.Values.Add(new Vector4(q.x, q.y, q.z, q.w));
        }
        clip.SkeletonTracks.Add(rot);
        return clip;
    }

    static Quaternion SampleLegRotation(SkeletalRig rig, AnimationClipData clip, float time)
    {
        var comp = rig.GetOrCompile(clip, null);
        var pose = new LocalPose(rig.JointCount); pose.CopyFrom(rig.Skeleton.RestPose);
        SamplingJob.Run(comp, Mathf.Clamp(time, 0f, comp.Duration), pose);
        int legJoint = rig.Skeleton.FindJoint("Leg");
        return pose.Rotations[legJoint];
    }

    public static void Run()
    {
        Section("Motion Matching: database + player");
        var scene = new Scene();
        var actor = scene.CreateGameObject("Actor");
        var skel = scene.CreateGameObject("Skeleton", actor.Transform).Transform;
        var root = scene.CreateGameObject("RootNode", skel).Transform; root.LocalPosition = new Vector3(0f, 1f, 0f);
        var leg = scene.CreateGameObject("Leg", root).Transform; leg.LocalPosition = new Vector3(0f, 0.5f, 0f);
        var foot = scene.CreateGameObject("Foot", leg).Transform; foot.LocalPosition = new Vector3(0f, 0.5f, 0f);
        var rig = SkeletalRig.Build(actor.Transform);

        var idle = MakeClip("Idle", new Vector3(0f, 1f, 0f), 5f);
        var walk = MakeClip("Walk", new Vector3(0f, 1f, 1.5f), 25f);
        var strafe = MakeClip("Strafe", new Vector3(1.5f, 1f, 0f), 20f, 1.2f);
        var config = new MotionMatchingConfig
        {
            FeatureJointNames = new[] { "Foot" }, SampleRate = 30f, BlendDuration = 0.2f,
            TrajectorySteps = new[] { 0.2f, 0.4f, 0.7f }, PoseWeight = 1f, VelocityWeight = 1f, TrajectoryWeight = 1f,
        };
        var player = MotionMatchingPlayer.Build(rig, new[] { idle, walk, strafe }, config);
        Check(player != null && player.Database != null && player.ClipCount == 3, "MotionMatchingPlayer compiles clips and builds a database");
        var db = player.Database;
        Check(db.FrameCount == 90 && db.FeatureSize == 15 && db.FeatureJoints.Length == 1 && db.FeatureJoints[0] == rig.Skeleton.FindJoint("Foot") && MathF.Abs(db.Height - 1f) < 1e-3f,
            $"database has 3 clips x 30 frames, 15 features (pose 3 + velocity 3 + trajectory 9), height-normalized (frames {db.FrameCount}, feature size {db.FeatureSize}, height {db.Height:F3})");

        // Direct query: pose from a walk frame + forward velocity must select the Walk clip and a nearby frame with near-zero cost.
        var walkCompiled = rig.GetOrCompile(walk, null);
        var lp = new LocalPose(rig.JointCount); lp.CopyFrom(rig.Skeleton.RestPose);
        SamplingJob.Run(walkCompiled, 0.4f, lp);
        var mp = new ModelPose(rig.JointCount); LocalToModelJob.Run(rig.Skeleton, lp, mp, false);
        var query = db.BuildQuery(mp, new Vector3(0f, 0f, 1.5f));
        int bestWalk = db.Search(query, out float walkCost);
        SamplingJob.Run(rig.GetOrCompile(strafe, null), 0.4f, lp); LocalToModelJob.Run(rig.Skeleton, lp, mp, false);
        db.BuildQuery(mp, new Vector3(1.5f, 0f, 0f), query);
        int bestStrafe = db.Search(query, out float strafeCost);
        Check(db.ClipIndex[bestWalk] == 1 && walkCost < 0.02f && db.ClipIndex[bestStrafe] == 2 && strafeCost < 0.02f,
            $"database search matches the correct clip for pose+velocity queries (walk cost {walkCost:F4}, strafe cost {strafeCost:F4})");
        Check(MathF.Abs(db.Time[bestWalk] - 0.4f) < 0.08f, $"matched frame is near the queried clip time (frame time {db.Time[bestWalk]:F2}s)");

        // Player: initial state Idle, forward velocity switches to Walk with crossfade.
        player.SetState(0, 0f);
        var forward = new Vector3(0f, 0f, 1.5f);
        player.Update(1f / 60f, true, forward);
        Check(player.CurrentClipIndex == 1 && player.IsBlending && player.LastSearchEvaluations == 90 && player.BlendProgress == 0f,
            $"forward velocity matches Walk and starts a crossfade (clip {player.CurrentClipIndex}, cost {player.LastSearchCost:F3})");
        player.Evaluate();
        Quaternion prevLeg = SampleLegRotation(rig, idle, 1f / 60f);
        Check(Quaternion.Angle(leg.LocalRotation, prevLeg) < 1.5f, $"crossfade starts from the previous (Idle) pose (error {Quaternion.Angle(leg.LocalRotation, prevLeg):F2} deg)");
        for (int i = 0; i < 6; i++) player.Update(1f / 60f, true, forward);
        player.Evaluate();
        Quaternion walkLeg = SampleLegRotation(rig, walk, player.CurrentTime);
        float totalAngle = Quaternion.Angle(prevLeg, walkLeg);
        float progressed = Quaternion.Angle(prevLeg, leg.LocalRotation);
        float ratio = totalAngle > 0.1f ? progressed / totalAngle : 1f;
        Check(player.IsBlending && MathF.Abs(player.BlendProgress - 0.5f) < 0.06f && MathF.Abs(ratio - player.BlendProgress) < 0.12f,
            $"mid-crossfade blends Idle and Walk poses (rotation progress {ratio:F2} vs blend progress {player.BlendProgress:F2})");
        for (int i = 0; i < 8; i++) player.Update(1f / 60f, true, forward);
        player.Evaluate();
        walkLeg = SampleLegRotation(rig, walk, player.CurrentTime);
        Check(!player.IsBlending && player.CurrentClipIndex == 1 && Quaternion.Angle(leg.LocalRotation, walkLeg) < 2f,
            $"crossfade completes on the Walk clip (pose error {Quaternion.Angle(leg.LocalRotation, walkLeg):F2} deg)");

        // Desired velocity to the right -> Strafe clip.
        var right = new Vector3(1.5f, 0f, 0f);
        player.Update(1f / 60f, true, right);
        bool switchedStrafe = player.CurrentClipIndex == 2 && player.IsBlending;
        for (int i = 0; i < 15; i++) player.Update(1f / 60f, true, right);
        player.Evaluate();
        Quaternion strafeLeg = SampleLegRotation(rig, strafe, player.CurrentTime);
        Check(switchedStrafe && !player.IsBlending && Quaternion.Angle(leg.LocalRotation, strafeLeg) < 2f,
            $"changing the desired velocity to +X switches to Strafe and blends to its pose (error {Quaternion.Angle(leg.LocalRotation, strafeLeg):F2} deg)");

        // Idle again.
        player.Update(1f / 60f, true, Vector3.zero);
        bool switchedIdle = player.CurrentClipIndex == 0;
        for (int i = 0; i < 15; i++) player.Update(1f / 60f, true, Vector3.zero);
        player.Evaluate();
        Quaternion idleLeg = SampleLegRotation(rig, idle, player.CurrentTime);
        Check(switchedIdle && !player.IsBlending && Quaternion.Angle(leg.LocalRotation, idleLeg) < 2f,
            $"zero desired velocity switches back to the Idle clip (pose error {Quaternion.Angle(leg.LocalRotation, idleLeg):F2} deg)");

        // Continuity: continuing with the same velocity keeps advancing the clip without re-triggering blends every frame.
        int clipBefore = player.CurrentClipIndex;
        float timeBefore = player.CurrentTime;
        for (int i = 0; i < 5; i++) player.Update(1f / 60f, true, Vector3.zero);
        Check(player.CurrentClipIndex == clipBefore && MathF.Abs(player.CurrentTime - timeBefore) > 1e-4f && !player.IsBlending,
            "matched playback advances continuously without re-triggering blends while the query stays consistent");
    }
}
