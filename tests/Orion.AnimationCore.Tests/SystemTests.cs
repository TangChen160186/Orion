using Orion;
using Orion.Animation;
using Orion.AnimationCore;

namespace Orion.AnimationCore.Tests;

internal static class SystemTests
{
    static void Check(bool cond, string name) => Program._check(cond, name);
    static void Section(string name) => Console.WriteLine("== " + name + " ==");

    static AnimationClipData MakeSpinClip(float duration = 1f)
    {
        var clip = new AnimationClipData { Name = "Spin", SampleRate = 30f, Loop = true };
        var tr = new SkeletonTrack { Path = "RootNode/Bone", Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
        // 180 degrees over the clip (stays within the unambiguous 0..180 range reported by Quaternion.Angle)
        var q = Quaternion.AngleAxis(180f, Vector3.up);
        tr.Times.Add(0f); tr.Values.Add(new Vector4(0, 0, 0, 1));
        tr.Times.Add(duration); tr.Values.Add(new Vector4(q.x, q.y, q.z, q.w));
        clip.SkeletonTracks.Add(tr);
        return clip;
    }

    static (GameObject actor, Transform bone) MakeActor(Scene scene, string name, Vector3 pos)
    {
        var actor = scene.CreateGameObject(name);
        actor.Transform.LocalPosition = pos;
        var skel = scene.CreateGameObject("Skeleton", actor.Transform).Transform;
        var root = scene.CreateGameObject("RootNode", skel).Transform;
        var bone = scene.CreateGameObject("Bone", root).Transform; bone.LocalPosition = new Vector3(0f, 1f, 0f);
        var anim = actor.AddComponent<Animator>(); anim.PlayOnAwake = true;
        return (actor, bone);
    }

    static float Yaw(Transform t) => Quaternion.Angle(Quaternion.identity, t.LocalRotation);

    public static void Run()
    {
        Section("AnimationSystem: parallel update + animation LOD");
        var clip = MakeSpinClip(1f);

        // sequential reference: 0.5 s into a 180 deg/s clip -> 90 deg
        var refScene = new Scene();
        var (_, refBone) = MakeActor(refScene, "Ref", Vector3.zero);
        var refSys = new AnimationSystem();
        var refRt = refSys.GetRuntime(refBone.GameObject.GetComponent<Animator>());
        _ = refRt;
        var refAnimator = refScene.Find("Ref").GetComponent<Animator>();
        var rt0 = refSys.GetRuntime(refAnimator); rt0.Clip = clip; rt0.Playing = true;
        refSys.Update(refScene, 0.5f, true);
        float expected = Yaw(refBone);
        Check(MathF.Abs(expected - 90f) < 2f, $"sequential baseline advances the clip halfway at t=0.5s ({expected:F1} deg, expected 90)");

        // parallel: 8 independent actors all advance by the same amount
        var scene = new Scene();
        var bones = new List<Transform>();
        var actors = new List<GameObject>();
        for (int i = 0; i < 8; i++) { var (a, b) = MakeActor(scene, "Actor" + i, new Vector3(i * 2f, 0f, 0f)); actors.Add(a); bones.Add(b); }
        var sys = new AnimationSystem { ParallelUpdate = true };
        foreach (var a in actors)
        {
            var rt = sys.GetRuntime(a.GetComponent<Animator>());
            rt.Clip = clip; rt.Playing = true;
        }
        sys.Update(scene, 0.5f, true);
        bool allOk = true; float minA = 999f, maxA = 0f;
        foreach (var b in bones) { float a = Yaw(b); minA = MathF.Min(minA, a); maxA = MathF.Max(maxA, a); if (MathF.Abs(a - expected) > 2f) allOk = false; }
        Check(allOk, $"ParallelUpdate evaluates 8 characters concurrently with the same result as sequential ({minA:F1}..{maxA:F1} deg vs {expected:F1})");

        // animation LOD: near updates every frame, mid every 2nd, far every 4th
        var lodScene = new Scene();
        var (_, nearBone) = MakeActor(lodScene, "Near", Vector3.zero);
        var (_, midBone) = MakeActor(lodScene, "Mid", new Vector3(0f, 0f, 20f));
        var (_, farBone) = MakeActor(lodScene, "Far", new Vector3(0f, 0f, 60f));
        var lodSys = new AnimationSystem { AnimationLod = true, LodViewPosition = Vector3.zero, LodNearDistance = 15f, LodFarDistance = 40f };
        foreach (var go in lodScene.Roots)
        {
            var rt = lodSys.GetRuntime(go.GetComponent<Animator>());
            rt.Clip = clip; rt.Playing = true;
        }
        for (int f = 0; f < 4; f++) lodSys.Update(lodScene, 0.2f, true);
        float nearA = Yaw(nearBone), midA = Yaw(midBone), farA = Yaw(farBone);
        // 180 deg/s clip: near updates 4x -> 0.8 s -> 144 deg; mid frames 0,2 -> 0.4 s -> 72 deg; far frame 0 only -> 0.2 s -> 36 deg
        Check(MathF.Abs(nearA - 144f) < 2.5f && MathF.Abs(midA - 72f) < 2.5f && MathF.Abs(farA - 36f) < 2.5f,
            $"AnimationLod throttles updates by distance (near {nearA:F0} deg, mid {midA:F0} deg, far {farA:F0} deg; expected 144 / 72 / 36)");

        // Disabling LOD restores full-rate updates for the far actor (0.2 s + 0.2 s = 0.4 s -> 72 deg)
        lodSys.AnimationLod = false;
        lodSys.Update(lodScene, 0.2f, true);
        float farAfter = Yaw(farBone);
        Check(MathF.Abs(farAfter - 72f) < 2.5f, $"disabling AnimationLod resumes full-rate updates for far actors ({farAfter:F1} deg, expected 72)");
    }
}
