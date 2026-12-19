using Orion;
using Orion.Animation;
using Orion.AnimationCore;

namespace Orion.AnimationCore.Tests;

internal static class IKComponentTests
{
    static void Check(bool cond, string name) => Program._check(cond, name);
    static void Section(string name) => Console.WriteLine("== " + name + " ==");
    static float Dist(Vector3 a, Vector3 b) => (a - b).magnitude;

    static AnimationClipData MakeIdleClipOn(string path)
    {
        var clip = new AnimationClipData { Name = "Idle", SampleRate = 30f, Loop = true };
        var tr = new SkeletonTrack { Path = path, Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
        tr.Times.Add(0f); tr.Values.Add(new Vector4(0, 0, 0, 1));
        tr.Times.Add(1f); tr.Values.Add(new Vector4(0, 0, 0, 1));
        clip.SkeletonTracks.Add(tr);
        return clip;
    }

    public static void Run()
    {
        Section("IK constraints: TwoBoneIKConstraint component");
        var scene = new Scene();
        var actor = scene.CreateGameObject("Actor");
        var skel = scene.CreateGameObject("Skeleton", actor.Transform).Transform;
        var rootNode = scene.CreateGameObject("RootNode", skel).Transform; rootNode.LocalPosition = new Vector3(0f, 1f, 0f);
        var upper = scene.CreateGameObject("UpperLeg", rootNode).Transform; upper.LocalPosition = new Vector3(0f, 0f, 0f);
        var lower = scene.CreateGameObject("LowerLeg", upper).Transform; lower.LocalPosition = new Vector3(0f, -0.5f, 0f);
        var foot = scene.CreateGameObject("Foot", lower).Transform; foot.LocalPosition = new Vector3(0f, -0.5f, 0f);
        var animator = actor.AddComponent<Animator>(); animator.PlayOnAwake = false;
        var rt = new AnimatorRuntime { Component = animator, Clip = MakeIdleClipOn("RootNode/UpperLeg"), Playing = false };
        rt.Sample(0f);
        Check(Dist(foot.Position, Vector3.zero) < 5e-3f, $"without an IK constraint the foot stays at its rest pose (rotation quantization {Quaternion.Angle(upper.LocalRotation, Quaternion.identity):F2} deg)");

        var targetGo = scene.CreateGameObject("FootTarget"); targetGo.Transform.Position = new Vector3(0.4f, 0.45f, 0.25f);
        var poleGo = scene.CreateGameObject("KneePole"); poleGo.Transform.Position = new Vector3(0f, 0.5f, 1f);
        var ik = actor.AddComponent<TwoBoneIKConstraint>();
        ik.RootJoint = "RootNode/UpperLeg"; ik.MidJoint = "RootNode/UpperLeg/LowerLeg"; ik.TipJoint = "RootNode/UpperLeg/LowerLeg/Foot";
        ik.TargetPath = "FootTarget"; ik.PolePath = "KneePole"; ik.UsePole = true; ik.Weight = 1f;
        rt.Sample(0f);
        float err = Dist(foot.Position, targetGo.Transform.Position);
        bool lengthsOk = MathF.Abs(Dist(upper.Position, lower.Position) - 0.5f) < 2e-3f && MathF.Abs(Dist(lower.Position, foot.Position) - 0.5f) < 2e-3f;
        Check(err < 3e-3f && lengthsOk, $"TwoBoneIKConstraint drives the foot to the target Transform through the Animator post-process (error {err:E2}, lengths intact)");
        Check(lower.Position.z > 0.05f, $"pole Transform bends the knee toward +Z (knee z={lower.Position.z:F3})");

        targetGo.Transform.Position = new Vector3(-0.3f, 0.5f, 0.2f);
        rt.Sample(0f);
        Check(Dist(foot.Position, targetGo.Transform.Position) < 3e-3f, "moving the target Transform updates the solved pose on the next sample");

        ik.Weight = 0f;
        rt.Sample(0f);
        Check(Dist(foot.Position, Vector3.zero) < 2e-3f, "weight 0 restores the animated rest pose");
        ik.Weight = 1f;
        ik.Enabled = false;
        rt.Sample(0f);
        Check(Dist(foot.Position, Vector3.zero) < 2e-3f, "a disabled IK constraint is ignored");
        ik.Enabled = true;
        ik.PolePath = "";
        ik.PolePosition = new Vector3(0f, 0.5f, 1f);
        ik.TargetPath = "";
        ik.TargetPosition = new Vector3(0.3f, 0.55f, 0.2f);
        rt.Sample(0f);
        Check(Dist(foot.Position, new Vector3(0.3f, 0.55f, 0.2f)) < 3e-3f && lower.Position.z > 0.05f,
            "without target/pole Transforms the model-space TargetPosition / PolePosition fields are used");

        Section("IK constraints: LookAtIKConstraint component");
        var scene2 = new Scene();
        var actor2 = scene2.CreateGameObject("Actor");
        var skel2 = scene2.CreateGameObject("Skeleton", actor2.Transform).Transform;
        var root2 = scene2.CreateGameObject("RootNode", skel2).Transform; root2.LocalPosition = new Vector3(0f, 1f, 0f);
        var head = scene2.CreateGameObject("Head", root2).Transform; head.LocalPosition = new Vector3(0f, 0.4f, 0f);
        var anim2 = actor2.AddComponent<Animator>(); anim2.PlayOnAwake = false;
        var rt2 = new AnimatorRuntime { Component = anim2, Clip = MakeIdleClipOn("RootNode/Head"), Playing = false };
        rt2.Sample(0f);
        Check(Dist(head.Position, new Vector3(0f, 1.4f, 0f)) < 5e-3f && Quaternion.Angle(head.Rotation, Quaternion.identity) < 0.5f, "head starts at its rest pose (within compressed rotation precision)");
        var lookTarget = scene2.CreateGameObject("LookTarget"); lookTarget.Transform.Position = new Vector3(2f, 1.4f, 2f);
        var look = actor2.AddComponent<LookAtIKConstraint>();
        look.Joint = "RootNode/Head"; look.TargetPath = "LookTarget"; look.ForwardAxis = Vector3.forward; look.Weight = 1f;
        rt2.Sample(0f);
        Vector3 dir = (lookTarget.Transform.Position - head.Position).normalized;
        Check(Vector3.Dot(head.Forward, dir) > 0.999f, $"LookAtIKConstraint aligns the head forward axis with the target Transform (dot {Vector3.Dot(head.Forward, dir):F5})");
        look.Weight = 0f;
        rt2.Sample(0f);
        Check(Quaternion.Angle(head.Rotation, Quaternion.identity) < 0.5f, "LookAt weight 0 restores the animated pose");
        look.Weight = 1f;
        look.TargetPath = "";
        look.TargetPosition = new Vector3(2f, 1.4f, 0f);
        look.MaxAngleDegrees = 30f;
        rt2.Sample(0f);
        float clamped = Quaternion.Angle(Quaternion.identity, head.Rotation);
        Check(MathF.Abs(clamped - 30f) < 1f, $"max angle clamps the look-at rotation ({clamped:F2} deg, expected 30)");
        look.MaxAngleDegrees = 0f;
        look.TargetPosition = new Vector3(2f, 1.4f, 2f);
        look.UsePole = true;
        look.PolePosition = new Vector3(0f, 5f, 0f);
        rt2.Sample(0f);
        Vector3 aimDir = (look.TargetPosition - new Vector3(0f, 1.4f, 0f)).normalized;
        Vector3 up = head.Up;
        Vector3 upWanted = (new Vector3(0f, 5f, 0f) - new Vector3(0f, 1.4f, 0f));
        upWanted = (upWanted - aimDir * Vector3.Dot(upWanted, aimDir)).normalized;
        Check(Vector3.Dot(head.Forward, aimDir) > 0.999f && Vector3.Dot(up, upWanted) > 0.999f, "LookAt with pole control keeps the up axis aligned with the pole point");

        Section("IK hook in AnimatorControllerRuntime + component serialization");
        var (scene3, actor3, bone3) = BuildSmallActor();
        var clip3 = MakeIdleClipOn("RootNode/Bone");
        var ctrl = new AnimatorControllerData { Name = "C", DefaultState = "Base" };
        ctrl.States.Add(new ControllerState { Name = "Base", Motion = new ControllerMotion { Type = ControllerMotionType.Clip, ClipGuid = "idle" } });
        var rig = SkeletalRig.Build(actor3.Transform);
        var crt = new AnimatorControllerRuntime(rig, ctrl, guid => guid == "idle" ? clip3 : null);
        bool hookRan = false;
        crt.PostProcessPose = (r, pose, flags, dt) =>
        {
            hookRan = true;
            int bj = r.Skeleton.FindJoint("Bone");
            pose.Rotations[bj] = Quaternion.AngleAxis(40f, Vector3.up);
            flags[bj] |= SkeletalRig.FlagRotation;
        };
        crt.Evaluate();
        Check(hookRan && Quaternion.Angle(bone3.LocalRotation, Quaternion.AngleAxis(40f, Vector3.up)) < 0.2f,
            "PostProcessPose runs on the blended pose before transforms are written and can write modified channels");

        var serScene = new Scene();
        var serActor = serScene.CreateGameObject("Actor");
        var serAnim = serActor.AddComponent<Animator>(); serAnim.ControllerGuid = "ctrl-guid"; serAnim.ApplyRootMotion = true;
        var serIk = serActor.AddComponent<TwoBoneIKConstraint>();
        serIk.RootJoint = "A"; serIk.MidJoint = "B"; serIk.TipJoint = "C"; serIk.TargetPath = "Target"; serIk.TargetOffset = new Vector3(0.1f, 0.2f, 0.3f);
        serIk.TargetPosition = new Vector3(1, 2, 3); serIk.PolePath = "Pole"; serIk.PolePosition = new Vector3(0, 0, 2); serIk.UsePole = false; serIk.Weight = 0.6f;
        var serLook = serActor.AddComponent<LookAtIKConstraint>();
        serLook.Joint = "Head"; serLook.TargetPath = "LookAt"; serLook.TargetPosition = new Vector3(4, 5, 6); serLook.ForwardAxis = new Vector3(0, 0, 1); serLook.UpAxis = new Vector3(0, 1, 0);
        serLook.UsePole = true; serLook.PolePath = "Up"; serLook.PolePosition = new Vector3(0, 3, 1); serLook.Weight = 0.8f; serLook.MaxAngleDegrees = 45f;
        string json = SceneSerializer.Save(serScene);
        var loaded = SceneSerializer.Load(json, null);
        var la = loaded?.Find("Actor");
        var ik2 = la?.GetComponent<TwoBoneIKConstraint>();
        var lk2 = la?.GetComponent<LookAtIKConstraint>();
        var an2 = la?.GetComponent<Animator>();
        bool serOk = ik2 != null && lk2 != null && an2 != null
            && ik2.RootJoint == "A" && ik2.MidJoint == "B" && ik2.TipJoint == "C" && ik2.TargetPath == "Target" && Dist(ik2.TargetOffset, new Vector3(0.1f, 0.2f, 0.3f)) < 1e-5f
            && Dist(ik2.TargetPosition, new Vector3(1, 2, 3)) < 1e-5f && ik2.UsePole == false && Dist(ik2.PolePosition, new Vector3(0, 0, 2)) < 1e-5f && MathF.Abs(ik2.Weight - 0.6f) < 1e-5f
            && lk2.Joint == "Head" && lk2.TargetPath == "LookAt" && Dist(lk2.TargetPosition, new Vector3(4, 5, 6)) < 1e-5f && lk2.UsePole && lk2.PolePath == "Up" && MathF.Abs(lk2.MaxAngleDegrees - 45f) < 1e-4f
            && an2.ControllerGuid == "ctrl-guid" && an2.ApplyRootMotion;
        Check(serOk, "SceneSerializer round trips Animator + TwoBoneIKConstraint + LookAtIKConstraint fields");
    }

    static (Scene scene, GameObject actor, Transform bone) BuildSmallActor()
    {
        var scene = new Scene();
        var actor = scene.CreateGameObject("Actor");
        var skel = scene.CreateGameObject("Skeleton", actor.Transform).Transform;
        var root = scene.CreateGameObject("RootNode", skel).Transform; root.LocalPosition = new Vector3(0f, 1f, 0f);
        var bone = scene.CreateGameObject("Bone", root).Transform;
        return (scene, actor, bone);
    }
}
