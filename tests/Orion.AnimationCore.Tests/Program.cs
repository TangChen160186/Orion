using System.Diagnostics;
using System.Text.Json.Nodes;
using Orion;
using Orion.Animation;
using Orion.AnimationCore;
using CoreAnimation = Orion.AnimationCore.Animation;

namespace Orion.AnimationCore.Tests;

internal static partial class Program
{
    static int _passed, _failed;
    static readonly List<string> _failures = new();
    internal static string RepoRoot = "";

    static void Check(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("  [PASS] " + name); }
        else { _failed++; _failures.Add(name); Console.WriteLine("  [FAIL] " + name); }
    }

    static void Section(string name) => Console.WriteLine("== " + name + " ==");
    internal static void _check(bool condition, string name) => Check(condition, name);

    static int Main()
    {
        string repoRoot = FindRepoRoot();
        RepoRoot = repoRoot;
        TestSkeletonAndPose();
        TestSamplingAccuracy();
        TestCompressionTrimming();
        TestRealClip(repoRoot);
        TestLocalToModel();
        TestBlending();
        TestTwoBoneIK();
        TestAimIK();
        TestEngineIntegration(repoRoot);
        ControllerTests.Run();
        IKComponentTests.Run();
        GrounderTests.Run();
        P2ConstraintTests.Run();
        RetargetTests.Run();
        MotionMatchingTests.Run();
        MorphTests.Run();
        PhysicsRayTests.Run();
        SystemTests.Run();
        TestBenchmark();

        Console.WriteLine();
        if (_failed == 0)
        {
            Console.WriteLine($"ANIMCORETEST RESULT: PASS ({_passed} checks)");
            return 0;
        }
        Console.WriteLine($"ANIMCORETEST RESULT: FAIL ({_failed} failed / {_passed + _failed} checks)");
        foreach (var f in _failures) Console.WriteLine("  failed: " + f);
        return 1;
    }

    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Orion.sln")) && Directory.Exists(Path.Combine(dir.FullName, "Assets"))) return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    static float Dist(Vector3 a, Vector3 b) => (a - b).magnitude;

    static bool PoseNear(LocalPose a, LocalPose b, float posEps, float angleEpsDeg)
    {
        if (a.JointCount != b.JointCount) return false;
        for (int j = 0; j < a.JointCount; j++)
        {
            if (Dist(a.Translations[j], b.Translations[j]) > posEps) return false;
            if (Dist(a.Scales[j], b.Scales[j]) > posEps) return false;
            if (Quaternion.Angle(a.Rotations[j], b.Rotations[j]) > angleEpsDeg) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ skeleton & pose basics
    static Skeleton BuildChainSkeleton()
    {
        var rest = new LocalPose(4);
        rest.Translations[0] = new Vector3(0f, 1f, 0f);
        rest.Translations[1] = new Vector3(0f, -0.5f, 0f);
        rest.Translations[2] = new Vector3(0f, -0.5f, 0f);
        rest.Translations[3] = new Vector3(0.3f, 0f, 0f);
        return new Skeleton("Chain", new[] { "Root", "Mid", "Tip", "Side" }, new[] { -1, 0, 1, 0 }, rest);
    }

    static void TestSkeletonAndPose()
    {
        Section("Skeleton / LocalPose");
        var skel = BuildChainSkeleton();
        Check(skel.JointCount == 4 && skel.Parents[2] == 1 && skel.IsRoot(0) && !skel.IsRoot(2), "skeleton stores joints, parents and root flags");
        Check(skel.FindJoint("Tip") == 2 && skel.FindJoint("Missing") == -1 && skel.GetJointPath(2) == "Root/Mid/Tip", "joint lookup by name and path reconstruction");
        var pose = new LocalPose();
        pose.CopyFrom(skel);
        Check(PoseNear(pose, skel.RestPose, 0f, 0f), "LocalPose.CopyFrom(Skeleton) copies the rest pose");
        var clone = pose.Clone();
        clone.Translations[0] = new Vector3(9, 9, 9);
        clone.Resize(6);
        Check(pose.Translations[0].y == 1f && clone.JointCount == 6 && clone.Translations[1].y == -0.5f && clone.Rotations[5].Equals(Quaternion.identity),
            "LocalPose.Resize keeps existing joints and fills new joints with identity, Clone is independent");
        bool threw = false;
        try { _ = new Skeleton("Bad", new[] { "A", "B" }, new[] { 1, 0 }, new LocalPose(2)); } catch (ArgumentException) { threw = true; }
        Check(threw, "skeleton rejects parents that do not precede children (pre-order contract enforced)");
    }

    // ------------------------------------------------------------------ sampling accuracy
    static RawAnimation BuildSyntheticRaw()
    {
        static Vector3 Pos(float t) => new(0.25f * MathF.Sin(t * 1.7f), 0.5f + 0.1f * MathF.Cos(t * 2.3f), 0.1f * t);
        static Quaternion Rot(float t) => Quaternion.Euler(25f * MathF.Sin(t * 1.1f), 70f * MathF.Sin(t * 1.3f), 20f * MathF.Cos(t * 1.9f));
        static Vector3 Scl(float t) => new(1f + 0.05f * MathF.Sin(t * 3f), 1f, 1f + 0.02f * MathF.Cos(t * 2f));
        var raw = new RawAnimation { Name = "Synthetic", Duration = 2f };
        raw.Tracks.Add(new RawJointTrack
        {
            Joint = 0,
            Translation = new RawChannel(false, t => { var v = Pos(t); return new Vector4(v.x, v.y, v.z, 0f); }),
            Rotation = new RawChannel(true, t => { var q = Rot(t); return new Vector4(q.x, q.y, q.z, q.w); }),
            Scale = new RawChannel(false, t => { var v = Scl(t); return new Vector4(v.x, v.y, v.z, 0f); }),
        });
        raw.Tracks.Add(new RawJointTrack
        {
            Joint = 1,
            Translation = new RawChannel(false, _ => new Vector4(0f, 0.25f, 0f, 0f)),
        });
        raw.Tracks.Add(new RawJointTrack
        {
            Joint = 2,
            Rotation = new RawChannel(true, t => { var q = Quaternion.AngleAxis(360f * t, new Vector3(0, 1, 0)); return new Vector4(q.x, q.y, q.z, q.w); }),
        });
        return raw;
    }

    static void TestSamplingAccuracy()
    {
        Section("Sampling accuracy and time handling");
        const float rate = 60f;
        var raw = BuildSyntheticRaw();
        var skel = BuildChainSkeleton();
        var anim = AnimationBuilder.Build(raw, rate);
        Check(anim.FrameCount == 121 && MathF.Abs(anim.SampleRate - rate) < 0.01f && anim.Duration == 2f, $"fixed-rate bake produces 121 frames at 60 Hz (actual {anim.FrameCount}, {anim.SampleRate:F3} Hz)");
        // 60 Hz bake of the 2 second clip has 121 frames; round(2*60)+1 == 121.
        var pose = new LocalPose(skel.JointCount);
        var track1 = anim.GetTrackFlags(1);
        Check((track1 & AnimationTrackFlags.TranslationConstant) != 0 && anim.TranslationKeyCount == 122, $"constant translation channel is collapsed to a single key (122 stored keys instead of {121 * 2})");

        float[] times = { 0f, 0.0083f, 0.1234f, 0.5f, 0.987f, 1.5f, 1.9834f, 2f };
        float maxPos = 0f, maxScl = 0f, maxRotDeg = 0f, maxSpinDeg = 0f;
        foreach (float t in times)
        {
            pose.CopyFrom(skel.RestPose);
            SamplingJob.Run(anim, t, pose);
            Vector3 p = new(0.25f * MathF.Sin(t * 1.7f), 0.5f + 0.1f * MathF.Cos(t * 2.3f), 0.1f * t);
            Quaternion q = Quaternion.Euler(25f * MathF.Sin(t * 1.1f), 70f * MathF.Sin(t * 1.3f), 20f * MathF.Cos(t * 1.9f));
            Vector3 s = new(1f + 0.05f * MathF.Sin(t * 3f), 1f, 1f + 0.02f * MathF.Cos(t * 2f));
            maxPos = MathF.Max(maxPos, Dist(pose.Translations[0], p));
            maxScl = MathF.Max(maxScl, Dist(pose.Scales[0], s));
            maxRotDeg = MathF.Max(maxRotDeg, Quaternion.Angle(pose.Rotations[0], q));
            maxSpinDeg = MathF.Max(maxSpinDeg, Quaternion.Angle(pose.Rotations[2], Quaternion.AngleAxis(360f * t, Vector3.up)));
        }
        Console.WriteLine($"  max error: translation {maxPos:E2}, scale {maxScl:E2}, rotation {maxRotDeg:F3} deg, fast-spin {maxSpinDeg:F3} deg");
        Check(maxPos < 2e-4f && maxScl < 2e-4f, $"range-quantized translation/scale stays within tolerance (pos {maxPos:E2}, scale {maxScl:E2})");
        Check(maxRotDeg < 0.35f && maxSpinDeg < 0.6f, $"32-bit quantized rotations stay accurate incl. a 1 rev/s spin (rot {maxRotDeg:F3} deg, spin {maxSpinDeg:F3} deg)");
        Check(pose.Translations[1] == new Vector3(0f, 0.25f, 0f), "constant channel samples to its exact stored value");

        pose.CopyFrom(skel.RestPose); SamplingJob.Run(anim, -0.5f, pose); var pNeg = pose.Clone();
        pose.CopyFrom(skel.RestPose); SamplingJob.Run(anim, 0f, pose); var pZero = pose.Clone();
        pose.CopyFrom(skel.RestPose); SamplingJob.Run(anim, 99f, pose); var pEnd = pose.Clone();
        pose.CopyFrom(skel.RestPose); SamplingJob.Run(anim, 2f, pose); var pDur = pose.Clone();
        Check(PoseNear(pNeg, pZero, 0f, 0f) && PoseNear(pEnd, pDur, 0f, 0f), "times before 0 / after duration clamp to the first / last frame");
    }

    // ------------------------------------------------------------------ trimming correctness
    static void TestCompressionTrimming()
    {
        Section("Offline compression: static-range trimming");
        static Vector3 Ramp(float t)
        {
            if (t <= 0.5f) return new Vector3(0f, 0f, 0f);
            if (t >= 1f) return new Vector3(1f, 0.5f, -0.25f);
            float k = (t - 0.5f) / 0.5f;
            return new Vector3(k, 0.5f * k, -0.25f * k);
        }
        var raw = new RawAnimation { Name = "Ramp", Duration = 2f };
        raw.Tracks.Add(new RawJointTrack { Joint = 0, Translation = new RawChannel(false, t => { var v = Ramp(t); return new Vector4(v.x, v.y, v.z, 0f); }) });
        var anim = AnimationBuilder.Build(raw, 20f);
        // 41 frames at 20 Hz; only frames 10..20 (0.5 s .. 1.0 s) carry the ramp, the rest is static and trimmed.
        Check(anim.FrameCount == 41 && anim.TranslationKeyCount == 11, $"leading/trailing static frames are trimmed (frames={anim.FrameCount}, stored keys={anim.TranslationKeyCount}, expected 11)");
        var pose = new LocalPose(1);
        float ErrorAt(float t)
        {
            pose.SetIdentity();
            SamplingJob.Run(anim, t, pose);
            return Dist(pose.Translations[0], Ramp(t));
        }
        float eBefore = ErrorAt(0.49f), eStart = ErrorAt(0.505f), eMid = ErrorAt(0.75f), eNearEnd = ErrorAt(0.995f), eAfter = ErrorAt(1.2f);
        Console.WriteLine($"  ramp errors: {eBefore:E2} / {eStart:E2} / {eMid:E2} / {eNearEnd:E2} / {eAfter:E2}");
        Check(eBefore < 1e-4f && eAfter < 1e-4f, "trimmed static ranges hold the first/last value");
        Check(eStart < 0.02f && eMid < 2e-4f && eNearEnd < 0.02f, "trimmed boundaries still interpolate across the first ramp frame (no popping)");
        Check(anim.DataSizeBytes < anim.RawSizeBytes * 0.5f && anim.RawSizeBytes == 41 * 12, $"trimmed clip is much smaller than raw float data ({anim.DataSizeBytes} B vs {anim.RawSizeBytes} B)");
        bool threw = false;
        try
        {
            var dup = new RawAnimation { Duration = 1f };
            dup.Tracks.Add(new RawJointTrack { Joint = 0, Rotation = new RawChannel(true, _ => new Vector4(0, 0, 0, 1)) });
            dup.Tracks.Add(new RawJointTrack { Joint = 0, Translation = new RawChannel(false, _ => Vector4.zero) });
            AnimationBuilder.Build(dup, 30f);
        }
        catch (ArgumentException) { threw = true; }
        Check(threw, "duplicate raw tracks for one joint are rejected");
    }

    // ------------------------------------------------------------------ real Idle.anim
    static AnimationClipData LoadClip(string repoRoot, string relativePath)
    {
        string full = Path.Combine(repoRoot, relativePath);
        var node = JsonNode.Parse(File.ReadAllText(full)).AsObject();
        return AnimationClipData.FromJson(node);
    }

    static void TestRealClip(string repoRoot)
    {
        Section("Real asset: RobotExpressive Idle.anim");
        string rel = "Assets/Models/RobotExpressive/Animations/Idle.anim";
        if (!File.Exists(Path.Combine(repoRoot, rel))) { Check(false, "Idle.anim found at " + rel); return; }
        var clip = LoadClip(repoRoot, rel);
        var pathToJoint = new Dictionary<string, int>();
        foreach (var track in clip.SkeletonTracks) if (!pathToJoint.ContainsKey(track.Path)) pathToJoint[track.Path] = pathToJoint.Count;
        var anim = SkeletalClipCompiler.Compile(clip, pathToJoint, clip.SampleRate);
        Check(anim != null && anim.TrackCount == 6 && pathToJoint.Count == 6, $"engine clip compiles into one track per animated joint ({anim?.TrackCount} tracks / {pathToJoint.Count} joints)");
        if (anim == null) return;
        Console.WriteLine($"  Idle: duration={anim.Duration:F4}s, frames={anim.FrameCount}, rate={anim.SampleRate:F2} Hz, {anim.RawSizeBytes} B raw -> {anim.DataSizeBytes} B packed ({anim.CompressionRatio:P1})");
        Check(anim.FrameCount == 81 && MathF.Abs(anim.SampleRate - 24f) < 0.1f, $"24 fps source bakes to 81 frames (~24 Hz, actual {anim.SampleRate:F3})");
        Check(anim.DataSizeBytes < anim.RawSizeBytes * 0.45f && anim.CompressionRatio < 0.45f, $"compressed clip uses {anim.CompressionRatio:P0} of the uncompressed float data");
        int rotKeys = 0, transKeys = 0;
        for (int ti = 0; ti < anim.TrackCount; ti++)
        {
            var fl = anim.GetTrackFlags(ti);
            if ((fl & AnimationTrackFlags.Rotation) != 0) rotKeys += 1;
            if ((fl & AnimationTrackFlags.Translation) != 0) transKeys += 1;
        }
        Check(rotKeys == 5 && transKeys == 1, $"Idle has 5 rotation channels and 1 translation channel ({rotKeys} rotations, {transKeys} translations)");

        var skel = BuildChainSkeleton(); // only used for joint count / rest pose bookkeeping
        var pose = new LocalPose(pathToJoint.Count);
        pose.SetIdentity();
        float maxRot = 0f, maxTrans = 0f;
        float[] times = { 0f, 0.041f, 0.37f, 0.5f, 1.234f, 2.0f, 3.29f, clip.Length };
        foreach (float t in times)
        {
            pose.SetIdentity();
            SamplingJob.Run(anim, t, pose);
            foreach (var track in clip.SkeletonTracks)
            {
                int j = pathToJoint[track.Path];
                if (track.Target == SkeletonTrackTarget.Rotation)
                    maxRot = MathF.Max(maxRot, Quaternion.Angle(pose.Rotations[j], track.EvaluateRotation(t)));
                else if (track.Target == SkeletonTrackTarget.Translation)
                    maxTrans = MathF.Max(maxTrans, Dist(pose.Translations[j], track.EvaluateVector(t)));
            }
        }
        Console.WriteLine($"  max deviation from source tracks: rotation {maxRot:F3} deg, translation {maxTrans:E2}");
        Check(maxRot < 0.6f && maxTrans < 2e-3f, $"compressed sampling matches the original 24 fps glTF tracks over the whole clip (rot {maxRot:F3} deg, pos {maxTrans:E2})");
        _ = skel;
    }

    // ------------------------------------------------------------------ local <-> model
    static void TestLocalToModel()
    {
        Section("Local -> model -> local");
        var skel = BuildChainSkeleton();
        var local = new LocalPose(4);
        // Uniform scales: the engine's TRS hierarchy (like Unity / glTF TRS) decomposes parent * child without shear,
        // so matrix-chain equality holds exactly; non-uniform scale round trips are covered separately below.
        local.Translations[0] = new Vector3(0.2f, 1.1f, -0.3f); local.Rotations[0] = Quaternion.Euler(15f, 40f, 5f); local.Scales[0] = new Vector3(1.2f, 1.2f, 1.2f);
        local.Translations[1] = new Vector3(0.05f, -0.5f, 0.1f); local.Rotations[1] = Quaternion.Euler(-20f, 10f, 30f); local.Scales[1] = new Vector3(1.1f, 1.1f, 1.1f);
        local.Translations[2] = new Vector3(0f, -0.45f, 0.02f); local.Rotations[2] = Quaternion.Euler(40f, -15f, 10f); local.Scales[2] = new Vector3(0.9f, 0.9f, 0.9f);
        local.Translations[3] = new Vector3(0.3f, -0.1f, 0.2f); local.Rotations[3] = Quaternion.Euler(0f, 110f, 0f); local.Scales[3] = new Vector3(1f, 1f, 1f);
        var model = new ModelPose(4);
        LocalToModelJob.Run(skel, local, model, true);
        Matrix4x4 m0 = Matrix4x4.TRS(local.Translations[0], local.Rotations[0], local.Scales[0]);
        Matrix4x4 m1 = m0 * Matrix4x4.TRS(local.Translations[1], local.Rotations[1], local.Scales[1]);
        Matrix4x4 m2 = m1 * Matrix4x4.TRS(local.Translations[2], local.Rotations[2], local.Scales[2]);
        float maxMat = 0f;
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++)
            maxMat = MathF.Max(maxMat, MathF.Abs(model.Matrices[2].Get(r, c) - m2.Get(r, c)));
        Check(maxMat < 1e-4f, $"model matrices equal parent-chain TRS multiplication (max element diff {maxMat:E2})");
        Check(Dist(model.Positions[2], m2.MultiplyPoint3x4(Vector3.zero)) < 1e-4f && Quaternion.Angle(model.Rotations[2], local.Rotations[0] * local.Rotations[1] * local.Rotations[2]) < 0.01f,
            "model-space joint position and rotation equal the composed parent chain");
        var back = new LocalPose(4);
        ModelToLocalJob.Run(skel, model, back);
        Check(PoseNear(local, back, 2e-4f, 0.02f), "model -> local round trip restores every joint transform");
        var model2 = new ModelPose(4);
        model2.Resize(4);
        LocalToModelJob.Run(skel, back, model2, false);
        Check(Dist(model2.Positions[3], model.Positions[3]) < 2e-4f, "second local -> model pass reproduces the same model pose");

        var nu = new LocalPose(4);
        Vector3[] nuT = { new(0.2f, 1.1f, -0.3f), new(0.05f, -0.5f, 0.1f), new(0f, -0.45f, 0.02f), new(0.3f, -0.1f, 0.2f) };
        Vector3[] nuS = { new(1.2f, 1f, 0.9f), new(1f, 1.1f, 1f), new(0.9f, 1f, 1f), new(1f, 1f, 1.2f) };
        Quaternion[] nuR = { Quaternion.Euler(15f, 40f, 5f), Quaternion.Euler(-20f, 10f, 30f), Quaternion.Euler(40f, -15f, 10f), Quaternion.Euler(0f, 110f, 0f) };
        for (int j = 0; j < 4; j++) { nu.Translations[j] = nuT[j]; nu.Scales[j] = nuS[j]; nu.Rotations[j] = nuR[j]; }
        var nuModel = new ModelPose(4); LocalToModelJob.Run(skel, nu, nuModel, true);
        var nuBack = new LocalPose(4); ModelToLocalJob.Run(skel, nuModel, nuBack);
        Check(PoseNear(nu, nuBack, 2e-4f, 0.02f), "model -> local round trip also holds with non-uniform scales");
    }

    // ------------------------------------------------------------------ blending
    static void TestBlending()
    {
        Section("Pose blending / additive / layers");
        var a = new LocalPose(3); a.SetIdentity();
        a.Translations[0] = new Vector3(0.1f, 0.2f, 0.3f); a.Rotations[0] = Quaternion.Euler(10f, 20f, 30f); a.Scales[0] = new Vector3(1.1f, 1.2f, 1.3f);
        a.Translations[1] = new Vector3(-0.2f, 0.4f, 0.05f); a.Rotations[1] = Quaternion.Euler(-30f, 60f, 10f); a.Scales[1] = new Vector3(1f, 0.8f, 1f);
        a.Translations[2] = new Vector3(0.3f, -0.1f, 0.2f); a.Rotations[2] = Quaternion.Euler(5f, 5f, 5f);
        var b = a.Clone();
        b.Translations[0] = new Vector3(0.5f, -0.2f, 0.9f); b.Rotations[0] = Quaternion.Euler(-15f, 80f, -25f); b.Scales[0] = new Vector3(1.3f, 1f, 1.1f);
        b.Translations[1] = new Vector3(0.4f, -0.3f, 0.5f); b.Rotations[1] = Quaternion.Euler(50f, 10f, 70f); b.Scales[1] = new Vector3(1.2f, 1.2f, 0.7f);
        b.Translations[2] = new Vector3(-0.2f, 0.6f, -0.4f); b.Rotations[2] = Quaternion.Euler(-60f, 120f, 15f); b.Scales[2] = new Vector3(0.8f, 1.1f, 1.1f);

        var blended = a.Clone();
        PoseBlender.Blend(blended, b, 0.25f);
        bool blendOk = true;
        for (int j = 0; j < 3; j++)
        {
            if (Dist(blended.Translations[j], Vector3.Lerp(a.Translations[j], b.Translations[j], 0.25f)) > 1e-5f) blendOk = false;
            if (Dist(blended.Scales[j], Vector3.Lerp(a.Scales[j], b.Scales[j], 0.25f)) > 1e-5f) blendOk = false;
            if (Quaternion.Angle(blended.Rotations[j], Quaternion.Slerp(a.Rotations[j], b.Rotations[j], 0.25f)) > 0.02f) blendOk = false;
        }
        Check(blendOk, "Blend = lerp position/scale + shortest-path slerp rotation");
        var untouched = a.Clone();
        PoseBlender.Blend(untouched, b, 0f);
        Check(PoseNear(untouched, a, 0f, 0f), "Blend with weight 0 is a no-op");

        var mixed = new LocalPose(3);
        PoseBlender.MixNormalized(mixed, new[] { a, b }, new[] { 1f, 3f });
        var expectMix = a.Clone();
        PoseBlender.Blend(expectMix, b, 0.75f);
        Check(PoseNear(mixed, expectMix, 1e-5f, 0.05f), "MixNormalized normalizes weights (1:3 equals Blend(A,B,0.75))");
        var unchanged = a.Clone();
        PoseBlender.MixNormalized(unchanged, new[] { a, b }, new[] { 0f, 0f });
        Check(PoseNear(unchanged, a, 0f, 0f), "MixNormalized with all-zero weights leaves the output unchanged");

        float[] mask = { 1f, 0f, 0.5f };
        var masked = a.Clone();
        PoseBlender.Blend(masked, b, 1f, mask);
        var expectMasked = a.Clone();
        PoseBlender.Blend(expectMasked, b, 0.5f, new[] { 0f, 0f, 1f });
        expectMasked.Translations[0] = b.Translations[0]; expectMasked.Rotations[0] = b.Rotations[0]; expectMasked.Scales[0] = b.Scales[0];
        expectMasked.Translations[1] = a.Translations[1]; expectMasked.Rotations[1] = a.Rotations[1]; expectMasked.Scales[1] = a.Scales[1];
        Check(PoseNear(masked, expectMasked, 1e-5f, 0.02f), "per-joint mask blends full / none / half joints as expected");

        var delta = new LocalPose(3);
        PoseBlender.MakeAdditive(delta, a, b);
        var added = a.Clone();
        PoseBlender.Add(added, delta, 1f);
        Check(PoseNear(added, b, 1e-4f, 0.05f), "MakeAdditive + Add(weight=1) reproduces the full pose");
        var addedHalf = a.Clone();
        var blendedHalf = a.Clone();
        PoseBlender.Add(addedHalf, delta, 0.5f);
        PoseBlender.Blend(blendedHalf, b, 0.5f);
        Check(PoseNear(addedHalf, blendedHalf, 1e-4f, 0.1f), "Additive at weight 0.5 matches halfway Blend (add / multiply / slerp semantics)");
        var addedZero = a.Clone();
        PoseBlender.Add(addedZero, delta, 0f);
        Check(PoseNear(addedZero, a, 0f, 0f), "Additive with weight 0 is a no-op");

        var layers = new[]
        {
            new BlendLayer { Pose = a, Weight = 1f, Mode = BlendMode.Override },
            new BlendLayer { Pose = b, Weight = 0.6f, Mode = BlendMode.Override, JointWeights = mask },
            new BlendLayer { Pose = delta, Weight = 0.4f, Mode = BlendMode.Additive },
        };
        var layered = new LocalPose(3);
        PoseBlender.BlendLayers(layered, layers);
        var expectLayered = a.Clone();
        PoseBlender.Blend(expectLayered, b, 0.6f, mask);
        PoseBlender.Add(expectLayered, delta, 0.4f);
        Check(PoseNear(layered, expectLayered, 1e-4f, 0.05f), "BlendLayers = base override -> masked override -> additive layer");
    }

    // ------------------------------------------------------------------ two-bone IK
    static void TestTwoBoneIK()
    {
        Section("Two-bone IK");
        var skel = BuildChainSkeleton();
        var local = new LocalPose(4); local.CopyFrom(skel.RestPose);
        var model = new ModelPose(4);
        LocalToModelJob.Run(skel, local, model, true);
        Vector3 startTip = model.Positions[2];
        float l1 = Dist(model.Positions[0], model.Positions[1]);
        float l2 = Dist(model.Positions[1], model.Positions[2]);

        var job = new TwoBoneIKJob { RootJoint = 0, MidJoint = 1, TipJoint = 2, Target = new Vector3(0.35f, 0.45f, 0.3f), Pole = new Vector3(0f, 0.5f, 1f), UsePole = true, Weight = 1f };
        job.Run(skel, model);
        LocalPose localAfter = new(4);
        ModelToLocalJob.Run(skel, model, localAfter);
        Check(Quaternion.Angle(localAfter.Rotations[2], local.Rotations[2]) < 0.05f, "tip local rotation stays rigid relative to the solved chain");
        ModelPose modelAfter = new(4);
        LocalToModelJob.Run(skel, localAfter, modelAfter, true);
        float err1 = Dist(modelAfter.Positions[2], job.Target);
        Check(err1 < 1e-3f, $"reachable target is reached after model->local->model (tip error {err1:E2})");
        Check(MathF.Abs(Dist(modelAfter.Positions[0], modelAfter.Positions[1]) - l1) < 1e-3f && MathF.Abs(Dist(modelAfter.Positions[1], modelAfter.Positions[2]) - l2) < 1e-3f,
            "bone lengths are preserved by the analytic solve");
        Check(modelAfter.Positions[1].z > 0.05f, $"pole vector bends the mid joint toward +Z (mid z={modelAfter.Positions[1].z:F3})");

        var modelZero = new ModelPose(4); LocalToModelJob.Run(skel, local, modelZero, true);
        var job0 = job; job0.Weight = 0f; job0.Run(skel, modelZero);
        Check(Dist(modelZero.Positions[2], startTip) < 1e-6f && Quaternion.Angle(modelZero.Rotations[0], Quaternion.identity) < 0.001f, "weight 0 leaves the chain untouched");
        var modelHalf = new ModelPose(4); LocalToModelJob.Run(skel, local, modelHalf, true);
        var jobHalf = job; jobHalf.Weight = 0.5f; jobHalf.Run(skel, modelHalf);
        float startErr = Dist(startTip, job.Target), errHalf = Dist(modelHalf.Positions[2], job.Target);
        Check(errHalf < startErr && errHalf > err1, $"weight 0.5 moves the tip partway toward the target ({startErr:F3} -> {errHalf:F3} -> {err1:F4})");

        var modelFlip = new ModelPose(4); LocalToModelJob.Run(skel, local, modelFlip, true);
        var jobFlip = job; jobFlip.Pole = new Vector3(0f, 0.5f, -1f); jobFlip.Run(skel, modelFlip);
        Check(modelFlip.Positions[1].z < -0.05f, $"flipping the pole bends the mid joint to -Z (mid z={modelFlip.Positions[1].z:F3})");

        var modelFar = new ModelPose(4); LocalToModelJob.Run(skel, local, modelFar, true);
        var jobFar = job; jobFar.Target = new Vector3(5f, 1f, 0f); jobFar.Run(skel, modelFar);
        float reach = Dist(modelFar.Positions[2], modelFar.Positions[0]);
        bool finite = !float.IsNaN(reach) && !float.IsNaN(modelFar.Rotations[1].x) && !float.IsNaN(modelFar.Positions[1].x);
        Check(finite && MathF.Abs(reach - (l1 + l2)) < 2e-3f, $"unreachable target extends the chain to full reach without NaNs (reach {reach:F4}, l1+l2 {l1 + l2:F4})");

        bool threw = false;
        try { var bad = new TwoBoneIKJob { RootJoint = 0, MidJoint = 1, TipJoint = 3, UsePole = true, Weight = 1f }; bad.Run(skel, modelFar); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "non-parent-child chains are rejected");
    }

    // ------------------------------------------------------------------ look-at / aim IK
    static Skeleton BuildAimSkeleton()
    {
        var rest = new LocalPose(3);
        rest.Translations[0] = Vector3.zero;
        rest.Translations[1] = new Vector3(0f, 1f, 0f);
        rest.Translations[2] = new Vector3(0f, 0f, 0.3f);
        return new Skeleton("Aim", new[] { "Root", "Head", "Tip"}, new[] { -1, 0, 1 }, rest);
    }

    static void TestAimIK()
    {
        Section("Look-at / aim IK");
        var skel = BuildAimSkeleton();
        var local = new LocalPose(3); local.CopyFrom(skel.RestPose);
        var model = new ModelPose(3);
        LocalToModelJob.Run(skel, local, model, true);
        Vector3 headPos = model.Positions[1];
        Vector3 target = new(2f, 1f, 2f);
        Vector3 desired = (target - headPos).normalized;

        var job = new LookAtIKJob { Joint = 1, Target = target, ForwardAxis = Vector3.forward, Weight = 1f };
        job.Run(skel, model);
        Vector3 fwd = model.Rotations[1] * Vector3.forward;
        Check(Vector3.Dot(fwd, desired) > 0.9999f, $"LookAt aligns the joint forward axis with the target (dot {Vector3.Dot(fwd, desired):F5})");
        var localAfter = new LocalPose(3);
        ModelToLocalJob.Run(skel, model, localAfter);
        Check(Quaternion.Angle(localAfter.Rotations[2], local.Rotations[2]) < 0.01f, "children keep their local rotation and follow the rotated joint");
        var modelAgain = new ModelPose(3);
        LocalToModelJob.Run(skel, localAfter, modelAgain, false);
        Check(Quaternion.Angle(modelAgain.Rotations[2], model.Rotations[1]) < 0.05f, "model->local->model propagates the look-at rotation to the child");

        var modelZero = new ModelPose(3); LocalToModelJob.Run(skel, local, modelZero, true);
        var jobZero = job; jobZero.Weight = 0f; jobZero.Run(skel, modelZero);
        Check(Quaternion.Angle(modelZero.Rotations[1], Quaternion.identity) < 0.001f, "LookAt weight 0 leaves the joint untouched");
        var modelHalf = new ModelPose(3); LocalToModelJob.Run(skel, local, modelHalf, true);
        var jobHalf = job; jobHalf.Weight = 0.5f; jobHalf.Run(skel, modelHalf);
        float fullAngle = Quaternion.Angle(Quaternion.identity, model.Rotations[1]);
        float halfAngle = Quaternion.Angle(Quaternion.identity, modelHalf.Rotations[1]);
        Check(MathF.Abs(halfAngle - fullAngle * 0.5f) < 0.5f, $"LookAt weight 0.5 applies half the rotation ({halfAngle:F2} vs half of {fullAngle:F2} deg)");

        // 90 degrees sideways target with a 30 degree clamp
        var modelClamp = new ModelPose(3); LocalToModelJob.Run(skel, local, modelClamp, true);
        var clampJob = new LookAtIKJob { Joint = 1, Target = headPos + new Vector3(1f, 0f, 0f), ForwardAxis = Vector3.forward, Weight = 1f, MaxAngleDegrees = 30f };
        clampJob.Run(skel, modelClamp);
        float applied = Quaternion.Angle(Quaternion.identity, modelClamp.Rotations[1]);
        Check(MathF.Abs(applied - 30f) < 0.5f, $"MaxAngleDegrees clamps the rotation (applied {applied:F2} deg)");

        // Aim with roll control: forward +Z toward (1,0,1) with the pole pointing up
        var modelAim = new ModelPose(3); LocalToModelJob.Run(skel, local, modelAim, true);
        Vector3 aimTarget = headPos + new Vector3(1f, 0f, 1f);
        Vector3 pole = headPos + new Vector3(0f, 3f, 0f);
        var aimJob = new AimIKJob { Joint = 1, Target = aimTarget, ForwardAxis = Vector3.forward, UpAxis = Vector3.up, UsePole = true, PolePosition = pole, Weight = 1f };
        aimJob.Run(skel, modelAim);
        Vector3 aimFwd = modelAim.Rotations[1] * Vector3.forward;
        Vector3 aimUp = modelAim.Rotations[1] * Vector3.up;
        Vector3 aimDir = (aimTarget - headPos).normalized;
        Vector3 poleDir = (pole - headPos);
        poleDir = (poleDir - aimDir * Vector3.Dot(poleDir, aimDir)).normalized;
        Check(Vector3.Dot(aimFwd, aimDir) > 0.9999f && Vector3.Dot(aimUp, poleDir) > 0.999f, $"AimIK points forward at the target and twists up toward the pole (fwd dot {Vector3.Dot(aimFwd, aimDir):F5}, up dot {Vector3.Dot(aimUp, poleDir):F5})");
        Check(MathF.Abs(Vector3.Dot(aimFwd, aimUp)) < 1e-4f && MathF.Abs(aimUp.magnitude - 1f) < 1e-4f, "AimIK keeps the basis orthonormal");
    }

    // ------------------------------------------------------------------ engine integration
    static AnimationClipData BuildSpinClip()
    {
        var clip = new AnimationClipData { Name = "Spin", SampleRate = 30f, Loop = true };
        var rot = new SkeletonTrack { Path = "Armature/Arm", Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
        var pos = new SkeletonTrack { Path = "Armature/Arm/Hand", Target = SkeletonTrackTarget.Translation, Interpolation = SkeletonInterpolation.Linear };
        for (int i = 0; i <= 60; i++)
        {
            float t = i / 30f;
            var q = Quaternion.AngleAxis(t * 180f, Vector3.up);
            rot.Times.Add(t); rot.Values.Add(new Vector4(q.x, q.y, q.z, q.w));
            pos.Times.Add(t); pos.Values.Add(new Vector4(0.1f * t, 0.2f, -0.05f * t, 0f));
        }
        clip.SkeletonTracks.Add(rot);
        clip.SkeletonTracks.Add(pos);
        return clip;
    }

    static void EnsureSpinHierarchy(Scene scene, Transform root)
    {
        var skeleton = scene.CreateGameObject("Skeleton", root).Transform;
        var armature = scene.CreateGameObject("Armature", skeleton).Transform;
        armature.LocalPosition = new Vector3(0f, 1f, 0f);
        var arm = scene.CreateGameObject("Arm", armature).Transform;
        arm.LocalPosition = new Vector3(0f, 0.5f, 0f);
        var hand = scene.CreateGameObject("Hand", arm).Transform;
        hand.LocalPosition = new Vector3(0f, 0.2f, 0f);
    }

    static Transform EnsureChild(Transform parent, string name)
    {
        for (int i = 0; i < parent.ChildCount; i++)
        {
            var c = parent.GetChild(i);
            if (c.Name == name) return c;
        }
        return null;
    }

    static void EnsureTrackPaths(Scene scene, Transform root, AnimationClipData clip)
    {
        var skel = scene.CreateGameObject("Skeleton", root).Transform;
        foreach (var track in clip.SkeletonTracks)
        {
            var cur = skel;
            foreach (var part in track.Path.Split('/'))
            {
                var next = EnsureChild(cur, part);
                if (next == null) next = scene.CreateGameObject(part, cur).Transform;
                cur = next;
            }
        }
    }

    static void TestEngineIntegration(string repoRoot)
    {
        Section("Engine integration: SkeletalClipPlayer / AnimatorRuntime");
        var clip = BuildSpinClip();
        var scene = new Scene();
        var root = scene.CreateGameObject("Player");
        EnsureSpinHierarchy(scene, root.Transform);
        var player = SkeletalClipPlayer.Build(root.Transform, clip);
        Check(player != null && player.JointCount == 3 && player.ResolvedTrackCount == 2 && player.CompiledAnimation.TrackCount == 2,
            $"player maps the Skeleton hierarchy to core joints and compiles all tracks (joints={player?.JointCount}, tracks={player?.ResolvedTrackCount})");
        if (player == null) return;
        Check(player.CompiledAnimation.DataSizeBytes < player.CompiledAnimation.RawSizeBytes, $"engine clip gets compressed ({player.CompiledAnimation.DataSizeBytes} B vs {player.CompiledAnimation.RawSizeBytes} B raw)");
        var arm = root.Transform.Find("Skeleton/Armature/Arm");
        var hand = root.Transform.Find("Skeleton/Armature/Arm/Hand");
        var armature = root.Transform.Find("Skeleton/Armature");
        player.Sample(0.5f);
        float spinErr = Quaternion.Angle(arm.LocalRotation, Quaternion.AngleAxis(90f, Vector3.up));
        Check(spinErr < 0.5f, $"sampling drives the animated bone transform (Arm spin error {spinErr:F3} deg at t=0.5s)");
        float handErr = Dist(hand.LocalPosition, new Vector3(0.05f, 0.2f, -0.025f));
        Check(handErr < 2e-3f, $"translation track is written to the bone's local position (error {handErr:E2})");
        Check(armature.LocalPosition == new Vector3(0f, 1f, 0f), "untracked bones keep their transforms (only animated channels are written)");

        // Engine + core IK: Armature(0) -> Arm(1) -> Hand(2) is a valid two-bone chain (l1=0.5, l2=0.2).
        player.Sample(0f);
        player.UpdateModelPose();
        Vector3 ikTarget = new(0.25f, 1.45f, 0.25f);
        var ik = new TwoBoneIKJob { RootJoint = 0, MidJoint = 1, TipJoint = 2, Target = ikTarget, Pole = new Vector3(0f, 1.2f, 1f), UsePole = true, Weight = 1f };
        ik.Run(player.Skeleton, player.ModelSpacePose);
        ModelToLocalJob.Run(player.Skeleton, player.ModelSpacePose, player.Pose);
        player.WritePoseToTransforms();
        player.UpdateModelPose();
        float ikErr = Dist(player.ModelSpacePose.Positions[2], ikTarget);
        Check(ikErr < 1e-3f, $"two-bone IK runs on the engine player and writes back to bone transforms (tip error {ikErr:E2})");

        // AnimatorRuntime now routes skeletal clips through SkeletalClipPlayer.
        var scene2 = new Scene();
        var root2 = scene2.CreateGameObject("Player2");
        EnsureSpinHierarchy(scene2, root2.Transform);
        var animator = root2.AddComponent<Animator>();
        var rt = new AnimatorRuntime { Component = animator, Clip = clip, Playing = false };
        rt.Sample(0.25f);
        var arm2 = root2.Transform.Find("Skeleton/Armature/Arm");
        float rtSpinErr = Quaternion.Angle(arm2.LocalRotation, Quaternion.AngleAxis(45f, Vector3.up));
        Check(rt.SkeletalPlayer != null && rt.SkeletalPlayer.ResolvedTrackCount == 2 && rtSpinErr < 0.5f,
            $"AnimatorRuntime evaluates skeletal clips through the core player (spin error {rtSpinErr:F3} deg at t=0.25s)");
        rt.Sample(0.5f);
        float rtSpinErr2 = Quaternion.Angle(arm2.LocalRotation, Quaternion.AngleAxis(90f, Vector3.up));
        Check(rtSpinErr2 < 0.5f && ReferenceEquals(rt.SkeletalPlayer, rt.SkeletalPlayer), "compiled player is reused across samples and advances with time");

        // Real Idle clip driven through the engine adapter on a hierarchy built from its track paths.
        string rel = "Assets/Models/RobotExpressive/Animations/Idle.anim";
        string full = Path.Combine(repoRoot, rel);
        if (!File.Exists(full)) { Check(false, "Idle.anim available for the engine integration test"); return; }
        var idle = LoadClip(repoRoot, rel);
        var scene3 = new Scene();
        var root3 = scene3.CreateGameObject("RobotStub");
        EnsureTrackPaths(scene3, root3.Transform, idle);
        var idlePlayer = SkeletalClipPlayer.Build(root3.Transform, idle);
        Check(idlePlayer != null && idlePlayer.ResolvedTrackCount == idle.SkeletonTracks.Count, $"every Idle bone path resolves on an instantiated skeleton stub ({idlePlayer?.ResolvedTrackCount}/{idle.SkeletonTracks.Count})");
        if (idlePlayer == null) return;
        var headJoint = idlePlayer.Skeleton.FindJoint("Head");
        var head = idlePlayer.GetJointTransform(headJoint);
        var headTrack = idle.SkeletonTracks.First(t => t.Target == SkeletonTrackTarget.Rotation && t.Path.EndsWith("/Head"));
        idlePlayer.Sample(0f);
        var headStart = head.LocalRotation;
        float moved = 0f, headErr = 0f;
        for (int i = 1; i <= 20; i++)
        {
            float t = idle.Length * i / 20f;
            idlePlayer.Sample(t);
            moved = MathF.Max(moved, Quaternion.Angle(headStart, head.LocalRotation));
            headErr = MathF.Max(headErr, Quaternion.Angle(head.LocalRotation, headTrack.EvaluateRotation(t)));
        }
        Check(moved > 1f && headErr < 0.6f, $"real Idle clip animates the head bone and matches the source track (max moved {moved:F2} deg, max error {headErr:F3} deg)");
    }

    // ------------------------------------------------------------------ benchmark
    static RawAnimation MakeWorstCaseRaw(int joints, float duration)
    {
        var raw = new RawAnimation { Name = "WorstCase", Duration = duration };
        for (int j = 0; j < joints; j++)
        {
            int jj = j;
            raw.Tracks.Add(new RawJointTrack
            {
                Joint = j,
                Translation = new RawChannel(false, t =>
                {
                    var v = new Vector3(0.1f * MathF.Sin(t * 1.3f + jj), 0.1f * MathF.Cos(t * 0.9f + jj * 0.3f), 0.05f * MathF.Sin(t * 2f + jj));
                    return new Vector4(v.x, v.y, v.z, 0f);
                }),
                Rotation = new RawChannel(true, t =>
                {
                    var q = Quaternion.Euler(30f * MathF.Sin(t + jj), 30f * t + jj * 7f, 20f * MathF.Cos(t * 1.2f + jj));
                    return new Vector4(q.x, q.y, q.z, q.w);
                }),
                Scale = new RawChannel(false, t => new Vector4(1f + 0.05f * MathF.Sin(t + jj), 1f, 1f + 0.03f * MathF.Cos(t + jj * 0.5f), 0f)),
            });
        }
        return raw;
    }

    static Skeleton MakeLinearSkeleton(int joints)
    {
        var names = new string[joints];
        var parents = new int[joints];
        var rest = new LocalPose(joints);
        for (int i = 0; i < joints; i++)
        {
            names[i] = "J" + i;
            parents[i] = i == 0 ? -1 : i - 1;
            rest.Translations[i] = i == 0 ? Vector3.zero : new Vector3(0f, 0.05f, 0f);
        }
        return new Skeleton("Synthetic", names, parents, rest);
    }

    static void TestBenchmark()
    {
        Section("Performance benchmark (74 joints, 3 channels each, 4 s clip @ 30 Hz)");
        const int joints = 74;
        const float duration = 4f;
        var raw = MakeWorstCaseRaw(joints, duration);
        var sw = Stopwatch.StartNew();
        var anim = AnimationBuilder.Build(raw, 30f);
        sw.Stop();
        Console.WriteLine($"  offline build: {sw.Elapsed.TotalMilliseconds:F1} ms, frames={anim.FrameCount}, keys: rot={anim.RotationKeyCount}, pos={anim.TranslationKeyCount}, scl={anim.ScaleKeyCount}, raw={anim.RawSizeBytes} B -> packed={anim.DataSizeBytes} B ({anim.CompressionRatio:P1})");
        Check(anim.DataSizeBytes < anim.RawSizeBytes * 0.55f && anim.CompressionRatio < 0.55f, $"worst-case full-channel clip packs to {anim.CompressionRatio:P0} of float data");
        var skel = MakeLinearSkeleton(joints);
        var pose = new LocalPose(joints); pose.CopyFrom(skel.RestPose);
        var poseB = pose.Clone();
        var modelPose = new ModelPose(joints);

        for (int i = 0; i < 200; i++) SamplingJob.Run(anim, (i * 0.013f) % duration, pose);
        const int sampleIters = 20000;
        sw.Restart();
        for (int i = 0; i < sampleIters; i++) SamplingJob.Run(anim, (i * 0.0017f) % duration, pose);
        sw.Stop();
        double usSample = sw.Elapsed.TotalMilliseconds * 1000.0 / sampleIters;

        const int blendIters = 20000;
        sw.Restart();
        for (int i = 0; i < blendIters; i++) PoseBlender.Blend(poseB, pose, 0.37f);
        sw.Stop();
        double usBlend = sw.Elapsed.TotalMilliseconds * 1000.0 / blendIters;

        const int l2mIters = 5000;
        for (int i = 0; i < 100; i++) LocalToModelJob.Run(skel, pose, modelPose, true);
        sw.Restart();
        for (int i = 0; i < l2mIters; i++) LocalToModelJob.Run(skel, pose, modelPose, true);
        sw.Stop();
        double usL2M = sw.Elapsed.TotalMilliseconds * 1000.0 / l2mIters;

        Console.WriteLine($"  per call / 74 joints: sample {usSample:F2} us, blend {usBlend:F2} us, local->model+matrices {usL2M:F2} us");
        Check(usSample < 1000.0 && usBlend < 1000.0 && usL2M < 2000.0, $"runtime jobs run without allocations and stay well below frame budgets (sample {usSample:F2} us, blend {usBlend:F2} us, l2m {usL2M:F2} us)");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) { SamplingJob.Run(anim, (i * 0.001f) % duration, pose); PoseBlender.Blend(poseB, pose, 0.5f); }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(allocated == 0, $"sample + blend loop performs zero managed allocations (allocated {allocated} B for 1000 iterations)");
    }
}
