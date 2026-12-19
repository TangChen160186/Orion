using System.Text.Json.Nodes;
using Orion;
using Orion.Animation;
using Orion.AnimationCore;
using Orion.Assets;
using CoreAnimation = Orion.AnimationCore.Animation;

namespace Orion.AnimationCore.Tests;

internal static class ControllerTests
{
    static void Check(bool cond, string name) => Program._check(cond, name);
    static void Section(string name) => Console.WriteLine("== " + name + " ==");

    static AnimationClipData MakeClip(string name, float fromYaw, float toYaw, float duration = 1f, bool loop = true)
    {
        var clip = new AnimationClipData { Name = name, SampleRate = 30f, Loop = loop };
        var tr = new SkeletonTrack { Path = "Root/Bone", Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
        var q0 = Quaternion.AngleAxis(fromYaw, Vector3.up);
        var q1 = Quaternion.AngleAxis(toYaw, Vector3.up);
        tr.Times.Add(0f); tr.Values.Add(new Vector4(q0.x, q0.y, q0.z, q0.w));
        tr.Times.Add(duration); tr.Values.Add(new Vector4(q1.x, q1.y, q1.z, q1.w));
        clip.SkeletonTracks.Add(tr);
        return clip;
    }

    static AnimationClipData MakeConstantClip(string name, float yaw, float duration = 1f)
        => MakeClip(name, yaw, yaw, duration);

    static AnimationClipData MakeRootMotionClip(string name, Vector3 endPos, float endYaw = 0f, float duration = 1f)
    {
        var clip = new AnimationClipData { Name = name, SampleRate = 30f, Loop = false };
        var tr = new SkeletonTrack { Path = "Root", Target = SkeletonTrackTarget.Translation, Interpolation = SkeletonInterpolation.Linear };
        tr.Times.Add(0f); tr.Values.Add(new Vector4(0, 0, 0, 0));
        tr.Times.Add(duration); tr.Values.Add(new Vector4(endPos.x, endPos.y, endPos.z, 0));
        clip.SkeletonTracks.Add(tr);
        if (MathF.Abs(endYaw) > 0.001f)
        {
            var rot = new SkeletonTrack { Path = "Root", Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
            var q = Quaternion.AngleAxis(endYaw, Vector3.up);
            rot.Times.Add(0f); rot.Values.Add(new Vector4(0, 0, 0, 1));
            rot.Times.Add(duration); rot.Values.Add(new Vector4(q.x, q.y, q.z, q.w));
            clip.SkeletonTracks.Add(rot);
        }
        return clip;
    }

    static (Scene scene, Transform actor, Transform rootBone, Transform bone) BuildActor(Vector3? actorPos = null)
    {
        var scene = new Scene();
        var actor = scene.CreateGameObject("Actor");
        actor.Transform.LocalPosition = actorPos ?? Vector3.zero;
        var skel = scene.CreateGameObject("Skeleton", actor.Transform).Transform;
        var rootT = scene.CreateGameObject("Root", skel).Transform;
        var boneT = scene.CreateGameObject("Bone", rootT).Transform;
        boneT.LocalPosition = new Vector3(0f, 1f, 0f);
        return (scene, actor.Transform, rootT, boneT);
    }

    static AnimatorControllerData MakeController(string defaultState, params (string name, ControllerState state)[] states)
    {
        var c = new AnimatorControllerData { Name = "Test" };
        foreach (var (_, st) in states) c.States.Add(st);
        c.DefaultState = defaultState;
        return c;
    }

    static ControllerState ClipState(string name, string clipGuid, bool loop = true)
        => new() { Name = name, Loop = loop, Motion = new ControllerMotion { Type = ControllerMotionType.Clip, ClipGuid = clipGuid } };

    public static void Run()
    {
        TestJson();
        TestDefaultStateAndSampling();
        TestTransitions();
        TestAnyStateAndTriggers();
        TestBlendTrees();
        TestLayers();
        TestAdditiveSyncAndTreeEvents();
        TestEvents();
        TestRootMotion();
        TestBinaryAndDiskCache();
        TestAssetDatabaseEndToEnd();
    }

    static void TestJson()
    {
        Section("Animator controller data / JSON");
        var c = new AnimatorControllerData { Name = "Locomotion" };
        var speed = c.AddParameter(ControllerParameterType.Float, "Speed"); speed.DefaultValue = 0.25f;
        var jump = c.AddParameter(ControllerParameterType.Trigger, "Jump");
        var run = c.AddParameter(ControllerParameterType.Bool, "Run"); run.DefaultValue = 1f;
        var loco = c.AddState("Locomotion");
        loco.Motion = new ControllerMotion { Type = ControllerMotionType.BlendTree1D, Parameter = "Speed" };
        loco.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "clipA", Threshold = 0f });
        loco.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "clipB", Threshold = 1f });
        loco.X = 120; loco.Y = 80;
        var jumpState = c.AddState("Jump");
        jumpState.Motion = new ControllerMotion { Type = ControllerMotionType.BlendTree2D, Parameter = "Speed", ParameterY = "Run" };
        jumpState.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "clipC", X = -1f, Y = 0.5f });
        var t = c.AddTransition("Locomotion", "Jump");
        t.Conditions.Add(new ControllerCondition { Parameter = "Jump", Mode = ControllerConditionMode.If });
        t.HasExitTime = true; t.ExitTime = 0.75f; t.Duration = 0.2f;
        var any = c.AddTransition(ControllerTransition.AnyState, "Locomotion");
        any.Conditions.Add(new ControllerCondition { Parameter = "Speed", Mode = ControllerConditionMode.Less, Threshold = 0.1f });

        string json = c.ToJson().ToJsonString();
        var back = AnimatorControllerData.FromJson(JsonNode.Parse(json).AsObject());
        bool ok = back.Parameters.Count == 3 && back.States.Count == 2 && back.Transitions.Count == 2 && back.DefaultState == "Locomotion"
            && back.Parameters[0].Name == "Speed" && back.Parameters[0].Type == ControllerParameterType.Float && MathF.Abs(back.Parameters[0].DefaultValue - 0.25f) < 1e-5f
            && back.Parameters[1].Type == ControllerParameterType.Trigger && back.Parameters[2].DefaultValue == 1f
            && back.States[0].Motion.Type == ControllerMotionType.BlendTree1D && back.States[0].Motion.BlendClips.Count == 2
            && back.States[0].Motion.BlendClips[1].Threshold == 1f && back.States[0].X == 120f
            && back.States[1].Motion.Type == ControllerMotionType.BlendTree2D && back.States[1].Motion.ParameterY == "Run"
            && back.States[1].Motion.BlendClips[0].X == -1f && back.States[1].Motion.BlendClips[0].Y == 0.5f
            && back.Transitions[0].Conditions[0].Mode == ControllerConditionMode.If && back.Transitions[0].HasExitTime && back.Transitions[0].ExitTime == 0.75f && back.Transitions[0].Duration == 0.2f
            && back.Transitions[1].FromState == ControllerTransition.AnyState && back.Transitions[1].Conditions[0].Mode == ControllerConditionMode.Less;
        Check(ok, "controller JSON round trip keeps parameters, states, blend trees, transitions and conditions");

        c.RenameParameter("Speed", "MoveSpeed");
        c.RenameState("Locomotion", "Loco");
        bool renamed = c.FindParameter("MoveSpeed") == 0 && c.FindParameter("Speed") < 0 && c.States[0].Motion.Parameter == "MoveSpeed"
            && c.States[1].Motion.Parameter == "MoveSpeed" && c.Transitions[0].FromState == "Loco" && c.Transitions[1].ToState == "Loco" && c.DefaultState == "Loco";
        Check(renamed, "renaming a parameter/state updates blend trees, transitions and default state");
        c.RemoveParameter("MoveSpeed");
        c.RemoveState("Jump");
        bool cleaned = c.FindParameter("MoveSpeed") < 0 && c.Transitions.Count == 1 && c.Transitions[0].Conditions.Count == 0 && c.States.Count == 1 && c.States[0].Motion.Parameter == "";
        Check(cleaned, "removing a parameter/state cleans references from transitions and motions");
    }

    static void TestDefaultStateAndSampling()
    {
        Section("Controller: default state + clip sampling");
        var clipA = MakeClip("A", 0f, 20f, 1f);
        var resolve = MakeResolver(("a", clipA));
        var ctrl = MakeController("A", ("A", ClipState("A", "a")));
        var (_, actor, _, bone) = BuildActor();
        var rig = SkeletalRig.Build(actor);
        var rt = new AnimatorControllerRuntime(rig, ctrl, resolve);
        Check(rt.CurrentStateName == "A" && !rt.IsInTransition && rt.NormalizedTime == 0f, "runtime starts in the controller's default state");
        rt.Evaluate();
        Check(Quaternion.Angle(bone.LocalRotation, Quaternion.identity) < 0.3f, "evaluate at normalized time 0 applies the first frame");
        rt.Update(0.5f, true);
        rt.Evaluate();
        Check(MathF.Abs(rt.NormalizedTime - 0.5f) < 1e-4f && MathF.Abs(Quaternion.Angle(Quaternion.identity, bone.LocalRotation) - 10f) < 0.5f,
            $"Update(dt) advances normalized time and Evaluate samples the clip (bone angle {Quaternion.Angle(Quaternion.identity, bone.LocalRotation):F2} deg, expected 10)");
        rt.Update(0.6f, true);
        rt.Evaluate();
        Check(rt.NormalizedTime < 0.2f && Quaternion.Angle(bone.LocalRotation, Quaternion.AngleAxis(rt.NormalizedTime * 20f, Vector3.up)) < 0.6f, "looping state wraps normalized time and samples the wrapped frame");
        var rtNoLoop = new AnimatorControllerRuntime(rig, MakeController("A", ("A", ClipState("A", "a", false))), resolve);
        rtNoLoop.Update(1.5f, true);
        Check(MathF.Abs(rtNoLoop.NormalizedTime - 1f) < 1e-5f, "non-looping state clamps normalized time at 1");
    }

    static void TestTransitions()
    {
        Section("Controller: conditions, crossfade, exit time");
        var clipA = MakeClip("A", 0f, 20f, 1f);
        var clipB = MakeConstantClip("B", 90f, 1f);
        var resolve = MakeResolver(("a", clipA), ("b", clipB));
        var ctrl = MakeController("A", ("A", ClipState("A", "a")), ("B", ClipState("B", "b")));
        var speed = ctrl.AddParameter(ControllerParameterType.Float, "Speed");
        var t = ctrl.AddTransition("A", "B");
        t.Conditions.Add(new ControllerCondition { Parameter = "Speed", Mode = ControllerConditionMode.Greater, Threshold = 0.5f });
        t.Duration = 0.4f;
        var (_, actor, _, bone) = BuildActor();
        var rig = SkeletalRig.Build(actor);
        var rt = new AnimatorControllerRuntime(rig, ctrl, resolve);
        string from = null, to = null;
        rt.StateChanged += (a, b) => { from = a; to = b; };

        rt.Update(0.01f, true);
        Check(rt.CurrentStateName == "A" && !rt.IsInTransition, "condition not met: state stays A");
        rt.SetFloat("Speed", 1f);
        rt.Update(0.01f, true);
        Check(rt.CurrentStateName == "B" && rt.PreviousStateName == "A" && rt.IsInTransition && from == "A" && to == "B",
            "float > threshold triggers transition, StateChanged fires and the previous state starts fading out");
        rt.Evaluate();
        Check(rt.TransitionProgress == 0f && Quaternion.Angle(bone.LocalRotation, Quaternion.AngleAxis(0.2f, Vector3.up)) < 1f, "crossfade starts from the previous state's pose (no pop)");
        rt.Update(0.2f, true);
        rt.Evaluate();
        float mid = Quaternion.Angle(Quaternion.identity, bone.LocalRotation);
        Check(MathF.Abs(rt.TransitionProgress - 0.5f) < 0.02f && mid > 38f && mid < 56f, $"crossfade blends source and target poses at half progress ({mid:F1} deg, progress {rt.TransitionProgress:F2})");
        rt.Update(0.25f, true);
        rt.Evaluate();
        Check(!rt.IsInTransition && rt.PreviousStateName == "" && MathF.Abs(Quaternion.Angle(Quaternion.identity, bone.LocalRotation) - 90f) < 1f,
            $"crossfade completes and the target state fully takes over ({Quaternion.Angle(Quaternion.identity, bone.LocalRotation):F2} deg)");

        // Exit time transition (no conditions, instant)
        var ctrl2 = MakeController("A", ("A", ClipState("A", "a")), ("B", ClipState("B", "b")));
        var exit = ctrl2.AddTransition("A", "B");
        exit.HasExitTime = true; exit.ExitTime = 0.5f; exit.Duration = 0f;
        var (_, actor2, _, bone2) = BuildActor();
        var rt2 = new AnimatorControllerRuntime(SkeletalRig.Build(actor2), ctrl2, resolve);
        rt2.Update(0.4f, true);
        Check(rt2.CurrentStateName == "A" && !rt2.IsInTransition, "exit-time transition does not fire before ExitTime");
        rt2.Update(0.15f, true);
        rt2.Evaluate();
        Check(rt2.CurrentStateName == "B" && !rt2.IsInTransition && MathF.Abs(Quaternion.Angle(Quaternion.identity, bone2.LocalRotation) - 90f) < 1f,
            "transition fires once normalized time passes ExitTime (instant when Duration is 0)");

        // Manual CrossFade and Play (clear the condition parameter so automatic transitions do not fire again)
        rt.SetFloat("Speed", 0f);
        Check(rt.CrossFade("A", 0.2f) && rt.CurrentStateName == "A" && rt.IsInTransition, "manual CrossFade switches state and starts a fade");
        Check(!rt.CrossFade("Missing", 0.1f), "CrossFade to an unknown state returns false");
        rt.Update(0.3f, true);
        Check(!rt.IsInTransition && rt.CurrentStateName == "A", "manual crossfade finishes after its duration");
    }

    static void TestAnyStateAndTriggers()
    {
        Section("Controller: AnyState, triggers, condition modes");
        var resolve = MakeResolver(("a", MakeConstantClip("A", 10f)), ("b", MakeConstantClip("B", 50f)), ("c", MakeConstantClip("C", 80f)));
        var ctrl = MakeController("A", ("A", ClipState("A", "a")), ("B", ClipState("B", "b")), ("C", ClipState("C", "c")));
        var jump = ctrl.AddParameter(ControllerParameterType.Trigger, "Jump");
        var mode = ctrl.AddParameter(ControllerParameterType.Int, "Mode"); mode.DefaultValue = 0;
        var flag = ctrl.AddParameter(ControllerParameterType.Bool, "Flag");
        var specific = ctrl.AddTransition("A", "C");
        specific.Conditions.Add(new ControllerCondition { Parameter = "Jump", Mode = ControllerConditionMode.If });
        specific.Duration = 0f;
        var any = ctrl.AddTransition(ControllerTransition.AnyState, "B");
        any.Conditions.Add(new ControllerCondition { Parameter = "Jump", Mode = ControllerConditionMode.If });
        any.Duration = 0f;
        var (_, actor, _, bone) = BuildActor();
        var rt = new AnimatorControllerRuntime(SkeletalRig.Build(actor), ctrl, resolve);

        rt.SetTrigger("Jump");
        Check(rt.GetTrigger("Jump"), "SetTrigger sets the trigger parameter");
        rt.Update(0.01f, true);
        Check(rt.CurrentStateName == "C" && !rt.GetTrigger("Jump"), "state-local transition is evaluated before AnyState and consumes its trigger");
        rt.Evaluate();
        Check(MathF.Abs(Quaternion.Angle(Quaternion.identity, bone.LocalRotation) - 80f) < 1f, "new state poses the skeleton on the next evaluation");

        rt.SetTrigger("Jump");
        rt.Update(0.01f, true);
        Check(rt.CurrentStateName == "B" && !rt.GetTrigger("Jump"), "AnyState transition fires from a state without local transitions and consumes the trigger");
        rt.SetTrigger("Jump");
        rt.Update(0.01f, true);
        Check(rt.CurrentStateName == "B" && rt.GetTrigger("Jump"), "AnyState transition to the current state is skipped unless CanTransitionToSelf is set (trigger kept)");
        rt.ResetTrigger("Jump");
        Check(!rt.GetTrigger("Jump"), "ResetTrigger clears the trigger");

        // Condition modes on Int/Bool
        var ctrl2 = MakeController("A", ("A", ClipState("A", "a")), ("B", ClipState("B", "b")));
        ctrl2.AddParameter(ControllerParameterType.Int, "Mode");
        ctrl2.AddParameter(ControllerParameterType.Bool, "Flag");
        var t2 = ctrl2.AddTransition("A", "B"); t2.Duration = 0f;
        t2.Conditions.Add(new ControllerCondition { Parameter = "Mode", Mode = ControllerConditionMode.Equals, Threshold = 2f });
        t2.Conditions.Add(new ControllerCondition { Parameter = "Flag", Mode = ControllerConditionMode.If });
        var (_, actor2, _, _) = BuildActor();
        var rt2 = new AnimatorControllerRuntime(SkeletalRig.Build(actor2), ctrl2, resolve);
        rt2.SetInt("Mode", 1); rt2.SetBool("Flag", true); rt2.Update(0.01f, true);
        Check(rt2.CurrentStateName == "A", "AND conditions require both conditions to pass");
        rt2.SetInt("Mode", 2); rt2.SetBool("Flag", false); rt2.Update(0.01f, true);
        Check(rt2.CurrentStateName == "A", "Bool If fails when the parameter is false");
        rt2.SetBool("Flag", true); rt2.Update(0.01f, true);
        Check(rt2.CurrentStateName == "B", "Int Equals + Bool If fire the transition once both pass");
    }

    static void TestBlendTrees()
    {
        Section("Controller: 1D / 2D blend trees");
        var resolve = MakeResolver(("slow", MakeConstantClip("Slow", 0f)), ("fast", MakeConstantClip("Fast", 60f)), ("slow90", MakeConstantClip("Fast90", 90f)), ("up", MakeConstantClip("Up", 180f)));
        var loco = new ControllerState
        {
            Name = "Loco",
            Motion = new ControllerMotion { Type = ControllerMotionType.BlendTree1D, Parameter = "Speed" },
        };
        loco.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "slow", Threshold = 0f });
        loco.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "fast", Threshold = 1f });
        var ctrl = MakeController("Loco", ("Loco", loco));
        ctrl.AddParameter(ControllerParameterType.Float, "Speed");
        var (_, actor, _, bone) = BuildActor();
        var rt = new AnimatorControllerRuntime(SkeletalRig.Build(actor), ctrl, resolve);
        float AngleAt(float speed)
        {
            rt.SetFloat("Speed", speed);
            rt.Evaluate();
            return Quaternion.Angle(Quaternion.identity, bone.LocalRotation);
        }
        float a0 = AngleAt(0f), aQuarter = AngleAt(0.25f), aHalf = AngleAt(0.5f), aOne = AngleAt(1f), aOver = AngleAt(3f), aUnder = AngleAt(-2f);
        Check(MathF.Abs(a0) < 0.6f && MathF.Abs(aQuarter - 15f) < 0.8f && MathF.Abs(aHalf - 30f) < 0.8f && MathF.Abs(aOne - 60f) < 0.8f && MathF.Abs(aOver - 60f) < 0.8f && MathF.Abs(aUnder) < 0.6f,
            $"1D blend tree blends clips by threshold and clamps outside the range (0/0.25/0.5/1 -> {a0:F1}/{aQuarter:F1}/{aHalf:F1}/{aOne:F1} deg)");

        // 2D directional tree, two children on the X axis: weights are 50/50 at the midpoint, 1/(d^2) weighted in between.
        var loco2d = new ControllerState
        {
            Name = "Loco2D",
            Motion = new ControllerMotion { Type = ControllerMotionType.BlendTree2D, Parameter = "MoveX", ParameterY = "MoveY" },
        };
        loco2d.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "slow", X = 0f, Y = 0f });
        loco2d.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "slow90", X = 1f, Y = 0f });
        var ctrl2 = MakeController("Loco2D", ("Loco2D", loco2d));
        ctrl2.AddParameter(ControllerParameterType.Float, "MoveX");
        ctrl2.AddParameter(ControllerParameterType.Float, "MoveY");
        var (_, actor2, _, bone2) = BuildActor();
        var rt2 = new AnimatorControllerRuntime(SkeletalRig.Build(actor2), ctrl2, resolve);
        float AngleAt2(AnimatorControllerRuntime rtx, Transform boneX, float x, float y)
        {
            rtx.SetFloat("MoveX", x); rtx.SetFloat("MoveY", y);
            rtx.Evaluate();
            return Quaternion.Angle(Quaternion.identity, boneX.LocalRotation);
        }
        float c0 = AngleAt2(rt2, bone2, 0f, 0f), x1 = AngleAt2(rt2, bone2, 1f, 0f), mid = AngleAt2(rt2, bone2, 0.5f, 0f), quarter = AngleAt2(rt2, bone2, 0.25f, 0f);
        Check(MathF.Abs(c0) < 0.6f && MathF.Abs(x1 - 90f) < 0.8f, $"2D blend tree hits exact child poses at child positions (0,0)/(1,0 -> {c0:F1}/{x1:F1} deg)");
        Check(MathF.Abs(mid - 45f) < 1.5f && MathF.Abs(quarter - 9f) < 1.5f, $"2D inverse-distance weights blend smoothly between children (0.5,0 -> {mid:F1} deg, 0.25,0 -> {quarter:F1} deg)");

        var loco3 = new ControllerState
        {
            Name = "Loco3",
            Motion = new ControllerMotion { Type = ControllerMotionType.BlendTree2D, Parameter = "MoveX", ParameterY = "MoveY" },
        };
        loco3.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "slow", X = 0f, Y = 0f });
        loco3.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "slow90", X = 1f, Y = 0f });
        loco3.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "up", X = 0f, Y = 1f });
        var ctrl3 = MakeController("Loco3", ("Loco3", loco3));
        ctrl3.AddParameter(ControllerParameterType.Float, "MoveX");
        ctrl3.AddParameter(ControllerParameterType.Float, "MoveY");
        var (_, actor3, _, bone3) = BuildActor();
        var rt3 = new AnimatorControllerRuntime(SkeletalRig.Build(actor3), ctrl3, resolve);
        float up1 = AngleAt2(rt3, bone3, 0f, 1f), diag = AngleAt2(rt3, bone3, 0.25f, 0f);
        Check(MathF.Abs(up1 - 180f) < 1.5f && diag > 10f && diag < 30f, $"3-child 2D tree reaches the Y child exactly and blends the others (0,1 -> {up1:F1} deg, 0.25,0 -> {diag:F1} deg)");
    }

    static AnimationClipData MakeMultiClip(string name, params (string path, float yaw)[] tracks)
    {
        var clip = new AnimationClipData { Name = name, SampleRate = 30f, Loop = true };
        foreach (var (path, yaw) in tracks)
        {
            var tr = new SkeletonTrack { Path = path, Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
            var q = Quaternion.AngleAxis(yaw, Vector3.up);
            tr.Times.Add(0f); tr.Values.Add(new Vector4(q.x, q.y, q.z, q.w));
            tr.Times.Add(1f); tr.Values.Add(new Vector4(q.x, q.y, q.z, q.w));
            clip.SkeletonTracks.Add(tr);
        }
        return clip;
    }

    static (Scene scene, Transform actor, Transform leg, Transform spine, Transform head) BuildLayerActor()
    {
        var scene = new Scene();
        var actor = scene.CreateGameObject("Actor");
        var skel = scene.CreateGameObject("Skeleton", actor.Transform).Transform;
        var root = scene.CreateGameObject("RootNode", skel).Transform; root.LocalPosition = new Vector3(0f, 1f, 0f);
        var leg = scene.CreateGameObject("Leg", root).Transform; leg.LocalPosition = new Vector3(0f, -0.5f, 0f);
        var spine = scene.CreateGameObject("Spine", root).Transform; spine.LocalPosition = new Vector3(0f, 0.5f, 0f);
        var head = scene.CreateGameObject("Head", spine).Transform; head.LocalPosition = new Vector3(0f, 0.3f, 0f);
        return (scene, actor.Transform, leg, spine, head);
    }

    static float YawOf(Transform t) => Quaternion.Angle(Quaternion.identity, t.LocalRotation);

    static void TestLayers()
    {
        Section("Controller: override layers + avatar masks");
        var baseClip = MakeMultiClip("Base", ("RootNode/Leg", 20f), ("RootNode/Spine/Head", 10f));
        var layerClip = MakeMultiClip("Upper", ("RootNode/Leg", 100f), ("RootNode/Spine", 70f), ("RootNode/Spine/Head", 80f));
        var relaxClip = MakeMultiClip("Relax", ("RootNode/Spine/Head", 0f));
        var resolve = MakeResolver(("base", baseClip), ("upper", layerClip), ("relax", relaxClip));

        AnimatorControllerData BuildController(float weight, params string[] mask)
        {
            var c = new AnimatorControllerData { Name = "Layered", DefaultState = "Base" };
            c.AddParameter(ControllerParameterType.Bool, "Relax");
            c.States.Add(ClipState("Base", "base"));
            var layer = c.AddLayer("Upper");
            layer.Weight = weight;
            foreach (var m in mask) layer.Mask.Add(m);
            layer.States.Add(ClipState("Aim", "upper"));
            layer.States.Add(ClipState("Relaxed", "relax", false));
            layer.DefaultState = "Aim";
            var tr = layer.AddTransition("Aim", "Relaxed");
            tr.Conditions.Add(new ControllerCondition { Parameter = "Relax", Mode = ControllerConditionMode.If });
            tr.Duration = 0f;
            return c;
        }

        var ctrl = BuildController(1f, "RootNode/Spine");
        var json = ctrl.ToJson().ToJsonString();
        var parsed = AnimatorControllerData.FromJson(JsonNode.Parse(json).AsObject());
        Check(parsed.Layers.Count == 1 && parsed.Layers[0].Name == "Upper" && MathF.Abs(parsed.Layers[0].Weight - 1f) < 1e-5f
            && parsed.Layers[0].Mask.Count == 1 && parsed.Layers[0].Mask[0] == "RootNode/Spine" && parsed.Layers[0].States.Count == 2
            && parsed.Layers[0].Transitions.Count == 1 && parsed.Layers[0].DefaultState == "Aim",
            "controller JSON round trip keeps override layers (name, weight, mask, states, transitions, default state)");
        var layerHelpers = parsed.AddLayer("Second");
        layerHelpers.AddState("Idle"); layerHelpers.AddState("Idle");
        bool helperOk = layerHelpers.States.Count == 2 && layerHelpers.States[1].Name == "Idle 2" && layerHelpers.RenameState("Idle", "A") && layerHelpers.FindState("A") == 0
            && layerHelpers.RemoveState("A") && layerHelpers.States.Count == 1 && parsed.RemoveLayer("Second") && parsed.Layers.Count == 1;
        Check(helperOk, "ControllerLayer state helpers (unique names, add/rename/remove) and RemoveLayer update references");

        var (_, actor, leg, spine, head) = BuildLayerActor();
        var rig = SkeletalRig.Build(actor);
        var rt = new AnimatorControllerRuntime(rig, ctrl, resolve);
        Check(rt.LayerCount == 2 && rt.GetLayerName(1) == "Upper" && rt.GetLayerCurrentStateName(1) == "Aim" && rt.GetLayerCurrentStateName(0) == "Base",
            "runtime compiles the base layer and each override layer as independent state machines");
        rt.Evaluate();
        float legA = YawOf(leg), spineA = YawOf(spine), headA = YawOf(head);
        Check(MathF.Abs(legA - 20f) < 1f && MathF.Abs(spineA - 70f) < 1f && MathF.Abs(headA - 80f) < 1f,
            $"subtree mask override replaces every animated joint in the masked subtree and leaves others untouched (leg {legA:F1} deg base, spine {spineA:F1} / head {headA:F1} deg override)");

        // Weight < 1 blends the layer over the base pose inside the mask.
        var ctrlHalf = BuildController(0.5f, "RootNode/Spine");
        var (_, actor2, leg2, _, head2) = BuildLayerActor();
        var rtHalf = new AnimatorControllerRuntime(SkeletalRig.Build(actor2), ctrlHalf, resolve);
        rtHalf.Evaluate();
        Check(MathF.Abs(YawOf(head2) - 45f) < 1.5f && MathF.Abs(YawOf(leg2) - 20f) < 1f,
            $"layer weight blends override toward the layer pose at half weight (head {YawOf(head2):F1} deg, expected 45; leg {YawOf(leg2):F1})");

        // Subtree mask vs exact joint path mask.
        var ctrlHeadOnly = BuildController(1f, "RootNode/Spine/Head");
        var (_, actor3, leg3, spine3, head3) = BuildLayerActor();
        var rtHead = new AnimatorControllerRuntime(SkeletalRig.Build(actor3), ctrlHeadOnly, resolve);
        rtHead.Evaluate();
        Check(MathF.Abs(YawOf(head3) - 80f) < 1f && MathF.Abs(YawOf(spine3)) < 0.5f && MathF.Abs(YawOf(leg3) - 20f) < 1f,
            $"exact joint path mask overrides only that joint (head {YawOf(head3):F1}, spine untouched {YawOf(spine3):F1}, leg base {YawOf(leg3):F1})");

        // Layer state machine transitions use shared parameters and do not disturb the base layer.
        var (_, actor4, leg4, _, head4) = BuildLayerActor();
        var rt2 = new AnimatorControllerRuntime(SkeletalRig.Build(actor4), ctrl, resolve);
        rt2.Evaluate();
        rt2.SetBool("Relax", true);
        rt2.Update(0.01f, true);
        rt2.Evaluate();
        Check(rt2.CurrentStateName == "Base" && rt2.GetLayerCurrentStateName(1) == "Relaxed" && MathF.Abs(YawOf(head4) - 0f) < 0.5f && MathF.Abs(YawOf(leg4) - 20f) < 1f,
            "override layer transitions independently (shared Bool parameter switches Aim -> Relaxed; base state and leg pose stay)");
        Check(rt2.CrossFadeLayer(1, "Aim", 0f) && rt2.GetLayerCurrentStateName(1) == "Aim" && !rt2.CrossFadeLayer(1, "Missing", 0f) && !rt2.CrossFadeLayer(5, "Aim", 0f),
            "CrossFadeLayer drives a specific layer and rejects unknown layer/state names");

        // Unmatched mask disables the layer's influence entirely.
        var ctrlNoMaskMatch = BuildController(1f, "Some/Unknown/Joint");
        var (_, actor5, leg5, _, head5) = BuildLayerActor();
        var rtNoMask = new AnimatorControllerRuntime(SkeletalRig.Build(actor5), ctrlNoMaskMatch, resolve);
        rtNoMask.Evaluate();
        Check(MathF.Abs(YawOf(head5) - 10f) < 1f && MathF.Abs(YawOf(leg5) - 20f) < 1f,
            "a mask that matches no joint leaves the base pose unchanged everywhere");

        // Transition completion in a layer resets joints the layer no longer animates to the base pose.
        var ctrlReset = BuildController(1f, "RootNode/Spine/Head");
        var (_, actor6, _, _, head6) = BuildLayerActor();
        var rtR = new AnimatorControllerRuntime(SkeletalRig.Build(actor6), ctrlReset, resolve);
        rtR.Evaluate();
        bool before = MathF.Abs(YawOf(head6) - 80f) < 1f;
        rtR.SetBool("Relax", true); rtR.Update(0.01f, true); rtR.Evaluate();
        Check(before && MathF.Abs(YawOf(head6)) < 0.5f, "after a layer state switch resets its joint to the layer's new pose (Relaxed 0 deg)");
    }

    static void TestAdditiveSyncAndTreeEvents()
    {
        Section("Controller: additive layers, synced phase, blend tree event frames");
        var baseClip = MakeMultiClip("Base", ("RootNode/Leg", 20f), ("RootNode/Spine/Head", 10f));
        var addClip = MakeMultiClip("Add", ("RootNode/Leg", 100f), ("RootNode/Spine", 30f), ("RootNode/Spine/Head", 70f));
        // additive clip also animates Spine position / scale to verify delta semantics
        var posTrack = new SkeletonTrack { Path = "RootNode/Spine", Target = SkeletonTrackTarget.Translation, Interpolation = SkeletonInterpolation.Linear };
        posTrack.Times.Add(0f); posTrack.Times.Add(1f);
        posTrack.Values.Add(new Vector4(0.1f, 0.5f, 0f, 0f)); posTrack.Values.Add(new Vector4(0.1f, 0.5f, 0f, 0f));
        addClip.SkeletonTracks.Add(posTrack);
        var sclTrack = new SkeletonTrack { Path = "RootNode/Spine", Target = SkeletonTrackTarget.Scale, Interpolation = SkeletonInterpolation.Linear };
        sclTrack.Times.Add(0f); sclTrack.Times.Add(1f);
        sclTrack.Values.Add(new Vector4(2f, 1f, 1f, 0f)); sclTrack.Values.Add(new Vector4(2f, 1f, 1f, 0f));
        addClip.SkeletonTracks.Add(sclTrack);
        var resolve = MakeResolver(("base", baseClip), ("add", addClip));

        AnimatorControllerData BuildAdditive(float weight, ControllerLayerMode mode, params string[] mask)
        {
            var c = new AnimatorControllerData { Name = "Additive", DefaultState = "Base" };
            c.States.Add(ClipState("Base", "base"));
            var layer = c.AddLayer("Add");
            layer.Weight = weight;
            layer.Mode = mode;
            foreach (var m in mask) layer.Mask.Add(m);
            layer.States.Add(ClipState("Add", "add"));
            layer.DefaultState = "Add";
            return c;
        }

        var ctrl = BuildAdditive(1f, ControllerLayerMode.Additive, "RootNode/Spine");
        var json = ctrl.ToJson().ToJsonString();
        var parsed = AnimatorControllerData.FromJson(JsonNode.Parse(json).AsObject());
        Check(parsed.Layers.Count == 1 && parsed.Layers[0].Mode == ControllerLayerMode.Additive && !parsed.Layers[0].SyncPhase,
            "controller JSON keeps layer mode (additive) and syncPhase");
        var parsedSync = AnimatorControllerData.FromJson(new AnimatorControllerData { Layers = { new ControllerLayer { SyncPhase = true, Mode = ControllerLayerMode.Additive } } }.ToJson());
        Check(parsedSync.Layers.Count == 1 && parsedSync.Layers[0].SyncPhase && parsedSync.Layers[0].Mode == ControllerLayerMode.Additive, "JSON round trip preserves syncPhase=true");

        var (_, actor, leg, spine, head) = BuildLayerActor();
        var rt = new AnimatorControllerRuntime(SkeletalRig.Build(actor), ctrl, resolve);
        rt.Evaluate();
        float legA = YawOf(leg), spineA = YawOf(spine), headA = YawOf(head);
        Check(MathF.Abs(legA - 20f) < 1f && MathF.Abs(spineA - 30f) < 1.2f && MathF.Abs(headA - 80f) < 1.5f,
            $"additive layer adds the delta relative to rest (leg {legA:F1} deg base only, spine {spineA:F1} deg = 0+30, head {headA:F1} deg = 10+70)");
        Vector3 sp = spine.LocalPosition, ss = spine.LocalScale;
        Check(MathF.Abs(sp.x - 0.1f) < 2e-3f && MathF.Abs(sp.y - 0.5f) < 2e-3f && MathF.Abs(ss.x - 2f) < 2e-2f && MathF.Abs(ss.y - 1f) < 2e-2f,
            $"additive layer adds position delta and multiplies scale ratio (spine pos {sp}, scale {ss})");

        var ctrlHalf = BuildAdditive(0.5f, ControllerLayerMode.Additive, "RootNode/Spine");
        var (_, actor2, leg2, spine2, head2) = BuildLayerActor();
        var rtHalf = new AnimatorControllerRuntime(SkeletalRig.Build(actor2), ctrlHalf, resolve);
        rtHalf.Evaluate();
        Check(MathF.Abs(YawOf(leg2) - 20f) < 1f && MathF.Abs(YawOf(spine2) - 15f) < 1.2f && MathF.Abs(YawOf(head2) - 45f) < 1.5f
            && MathF.Abs(spine2.LocalPosition.x - 0.05f) < 2e-3f && MathF.Abs(spine2.LocalScale.x - 1.5f) < 2e-2f,
            $"additive layer weight 0.5 scales rotation/position/scale deltas by half (spine {YawOf(spine2):F1} deg, head {YawOf(head2):F1} deg, pos.x {spine2.LocalPosition.x:F3}, scale.x {spine2.LocalScale.x:F2})");

        // SyncPhase: layer state with a 2 s clip follows the base 1 s normalized phase (0.5 -> 40 deg instead of 20 deg)
        var longClip = new AnimationClipData { Name = "Long", SampleRate = 30f, Loop = true };
        var longTrack = new SkeletonTrack { Path = "RootNode/Spine/Head", Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
        var qLong = Quaternion.AngleAxis(80f, Vector3.up);
        longTrack.Times.Add(0f); longTrack.Values.Add(new Vector4(0, 0, 0, 1));
        longTrack.Times.Add(2f); longTrack.Values.Add(new Vector4(qLong.x, qLong.y, qLong.z, qLong.w));
        longClip.SkeletonTracks.Add(longTrack);
        var resolve2 = MakeResolver(("base", baseClip), ("long", longClip));
        AnimatorControllerData BuildSynced(bool sync)
        {
            var c = new AnimatorControllerData { Name = "Sync", DefaultState = "Base" };
            c.States.Add(ClipState("Base", "base"));
            var layer = c.AddLayer("Upper");
            layer.Weight = 1f; layer.SyncPhase = sync; layer.Mask.Add("RootNode/Spine/Head");
            layer.States.Add(ClipState("Long", "long"));
            layer.DefaultState = "Long";
            return c;
        }
        var (_, actor3, _, _, head3) = BuildLayerActor();
        var rtSync = new AnimatorControllerRuntime(SkeletalRig.Build(actor3), BuildSynced(true), resolve2);
        rtSync.Update(0.5f, true);
        rtSync.Evaluate();
        var (_, actor4, _, _, head4) = BuildLayerActor();
        var rtFree = new AnimatorControllerRuntime(SkeletalRig.Build(actor4), BuildSynced(false), resolve2);
        rtFree.Update(0.5f, true);
        rtFree.Evaluate();
        float syncDeg = YawOf(head3), freeDeg = YawOf(head4);
        Check(MathF.Abs(syncDeg - 40f) < 1.5f && MathF.Abs(freeDeg - 20f) < 1.5f,
            $"SyncPhase slaves the layer to the base layer's normalized time (sync {syncDeg:F1} deg = 0.5*80, independent {freeDeg:F1} deg = 0.25*80)");

        // Blend tree events: dominant child clip fires its event frames
        var evClip = MakeConstantClip("Ev", 0f, 1f); evClip.Events.Add(new AnimationClipEvent(0.25f, "step")); evClip.Events.Add(new AnimationClipEvent(0.75f, "hit"));
        var otherClip = MakeConstantClip("Other", 30f, 1f); otherClip.Events.Add(new AnimationClipEvent(0.5f, "other"));
        var resolve3 = MakeResolver(("ev", evClip), ("other", otherClip));
        var loco = new ControllerState { Name = "Loco", Motion = new ControllerMotion { Type = ControllerMotionType.BlendTree1D, Parameter = "Speed" } };
        loco.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "ev", Threshold = 0f });
        loco.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = "other", Threshold = 1f });
        var ctrlEv = new AnimatorControllerData { Name = "EvCtrl", DefaultState = "Loco" };
        ctrlEv.AddParameter(ControllerParameterType.Float, "Speed");
        ctrlEv.States.Add(loco);
        var (_, actorEv, _, _) = BuildActor();
        var rtEv = new AnimatorControllerRuntime(SkeletalRig.Build(actorEv), ctrlEv, resolve3);
        var fired = new List<string>();
        rtEv.AnimationEvent += n => fired.Add(n);
        rtEv.Update(0.2f, true);
        rtEv.Update(0.1f, true);
        bool stepFired = fired.Count == 1 && fired[0] == "step";
        rtEv.SetFloat("Speed", 1f);
        rtEv.Update(0.2f, true);
        Check(stepFired && fired.Count == 2 && fired[1] == "other",
            $"blend tree state fires event frames from its dominant child clip (events: {string.Join(", ", fired)})");
    }

    static void TestEvents()
    {
        Section("Controller / clip events");
        var clip = MakeConstantClip("E", 0f, 1f);
        clip.Events.Add(new AnimationClipEvent(0.25f, "step"));
        clip.Events.Add(new AnimationClipEvent(0.75f, "hit"));
        var resolve = MakeResolver(("e", clip));
        var ctrl = MakeController("E", ("E", ClipState("E", "e")));
        var (_, actor, _, _) = BuildActor();
        var rt = new AnimatorControllerRuntime(SkeletalRig.Build(actor), ctrl, resolve);
        var fired = new List<string>();
        rt.AnimationEvent += n => fired.Add(n);
        rt.Update(0.2f, true);
        rt.Update(0.1f, true);
        Check(fired.Count == 1 && fired[0] == "step", "event fires when state normalized time crosses its event time");
        rt.Update(0.5f, true);
        Check(fired.Count == 2 && fired[1] == "hit", "second event fires in order");
        rt.Update(0.25f, true);
        Check(fired.Count == 2, "event near the clip end fires on wrap");
        rt.Update(0.2f, true);
        Check(fired.Count == 3 && fired[2] == "step", "events fire again on the next loop");

        // Legacy single-clip AnimatorRuntime event path
        var (scene, actor2, _, _) = BuildActor();
        var animator = actor2.GameObject.AddComponent<Animator>();
        animator.PlayOnAwake = true; animator.Loop = true;
        var art = new AnimatorRuntime { Component = animator, Clip = clip, Playing = true };
        var legacy = new List<string>();
        art.AnimationEvent += n => legacy.Add(n);
        art.Update(0.2f, true);
        art.Update(0.1f, true);
        art.Update(0.5f, true);
        Check(legacy.Count == 2 && legacy[0] == "step" && legacy[1] == "hit", "AnimatorRuntime fires clip events while advancing a single clip");
    }

    static void TestRootMotion()
    {
        Section("Root motion extraction");
        // Translation root motion
        var rmClip = MakeRootMotionClip("RM", new Vector3(0f, 0f, 2f), 0f, 1f);
        var resolve = MakeResolver(("rm", rmClip));
        var ctrl = MakeController("RM", ("RM", ClipState("RM", "rm", false)));
        var (_, actor, rootBone, _) = BuildActor(new Vector3(5f, 0f, 0f));
        var rt = new AnimatorControllerRuntime(SkeletalRig.Build(actor), ctrl, resolve) { ApplyRootMotion = true };
        rt.Evaluate();
        Check(Dist(actor.LocalPosition, new Vector3(5f, 0f, 0f)) < 1e-6f && Dist(rootBone.LocalPosition, Vector3.zero) < 1e-6f, "first frame establishes the root-motion baseline without moving the object");
        rt.Update(0.5f, true); rt.Evaluate();
        Check(Dist(actor.LocalPosition, new Vector3(5f, 0f, 1f)) < 2e-3f && Dist(rootBone.LocalPosition, Vector3.zero) < 1e-5f,
            $"half of the root motion is applied to the Animator transform and the root joint is pinned (pos {actor.LocalPosition})");
        rt.Update(0.5f, true); rt.Evaluate();
        Check(Dist(actor.LocalPosition, new Vector3(5f, 0f, 2f)) < 2e-3f && Dist(rootBone.LocalPosition, Vector3.zero) < 1e-5f,
            $"root motion accumulates over the clip and the skeleton root stays pinned (pos {actor.LocalPosition})");

        // Without ApplyRootMotion the root joint stays in the skeleton
        var (_, actorNo, rootBoneNo, _) = BuildActor();
        var rtNo = new AnimatorControllerRuntime(SkeletalRig.Build(actorNo), ctrl, resolve) { ApplyRootMotion = false };
        rtNo.Update(0.5f, true); rtNo.Evaluate();
        Check(Dist(actorNo.LocalPosition, Vector3.zero) < 1e-6f && Dist(rootBoneNo.LocalPosition, new Vector3(0f, 0f, 1f)) < 2e-3f,
            "with ApplyRootMotion off the root joint drives the skeleton in model space and the object stays put");

        // Rotation root motion
        var rotClip = MakeRootMotionClip("RotRM", Vector3.zero, 90f, 1f);
        var resolveRot = MakeResolver(("rot", rotClip));
        var ctrlRot = MakeController("R", ("R", ClipState("R", "rot", false)));
        var (_, actorRot, _, _) = BuildActor();
        var rtRot = new AnimatorControllerRuntime(SkeletalRig.Build(actorRot), ctrlRot, resolveRot) { ApplyRootMotion = true };
        rtRot.Evaluate(); rtRot.Update(0.5f, true); rtRot.Evaluate(); rtRot.Update(0.5f, true); rtRot.Evaluate();
        float yaw = Quaternion.Angle(Quaternion.identity, actorRot.LocalRotation);
        Check(MathF.Abs(yaw - 90f) < 1f, $"rotation root motion turns the Animator transform ({yaw:F2} deg)");

        // State switch resets stale channels to the rest pose
        var clipX = MakeClip("X", 0f, 0f, 1f);
        clipX.SkeletonTracks.Add(new SkeletonTrack { Path = "Root/Bone", Target = SkeletonTrackTarget.Translation, Interpolation = SkeletonInterpolation.Linear, Times = { 0f, 1f }, Values = { new Vector4(0.5f, 0.2f, 0f, 0f), new Vector4(0.5f, 0.2f, 0f, 0f) } });
        var clipY = MakeConstantClip("Y", 40f, 1f);
        var resolve2 = MakeResolver(("x", clipX), ("y", clipY));
        var ctrl2 = MakeController("X", ("X", ClipState("X", "x")), ("Y", ClipState("Y", "y")));
        var (_, actor2, _, bone2) = BuildActor();
        var rt2 = new AnimatorControllerRuntime(SkeletalRig.Build(actor2), ctrl2, resolve2);
        rt2.Evaluate();
        bool movedBefore = Dist(bone2.LocalPosition, new Vector3(0f, 1f, 0f)) > 0.1f;
        rt2.Play("Y"); rt2.Evaluate();
        Check(movedBefore && Dist(bone2.LocalPosition, new Vector3(0f, 1f, 0f)) < 1e-4f, "channels animated by a previous state are reset to rest after an instant state switch");
    }

    static void TestBinaryAndDiskCache()
    {
        Section("AnimationBinary / SkeletalClipCache");
        var raw = new RawAnimation { Name = "Bin", Duration = 1f };
        raw.Tracks.Add(new RawJointTrack
        {
            Joint = 0,
            Translation = new RawChannel(false, t => new Vector4(0.1f * MathF.Sin(t * 3f), 0.2f, 0f, 0f)),
            Rotation = new RawChannel(true, t => { var q = Quaternion.AngleAxis(t * 90f, Vector3.up); return new Vector4(q.x, q.y, q.z, q.w); }),
        });
        var anim = AnimationBuilder.Build(raw, 30f);
        byte[] bytes = AnimationBinary.ToBytes(anim, 111UL, 222UL);
        bool ok = AnimationBinary.TryFromBytes(bytes, out var loaded, out ulong src, out ulong skel);
        Check(ok && loaded != null && src == 111UL && skel == 222UL && loaded.TrackCount == anim.TrackCount && loaded.FrameCount == anim.FrameCount
            && loaded.RotationKeyCount == anim.RotationKeyCount && loaded.TranslationKeyCount == anim.TranslationKeyCount && loaded.DataSizeBytes == anim.DataSizeBytes,
            "AnimationBinary round trip preserves header, stamps and packed key arrays");
        if (loaded != null)
        {
            var pA = new LocalPose(2); var pB = new LocalPose(2);
            pA.SetIdentity(); pB.SetIdentity();
            bool same = true;
            for (int i = 0; i < 5; i++)
            {
                float t = i * 0.23f;
                SamplingJob.Run(anim, t, pA); SamplingJob.Run(loaded, t, pB);
                if (Quaternion.Angle(pA.Rotations[0], pB.Rotations[0]) > 0.01f || Dist(pA.Translations[0], pB.Translations[0]) > 1e-6f) same = false;
            }
            Check(same, "deserialized animation samples identically to the compiled original");
        }
        var badMagic = (byte[])bytes.Clone(); badMagic[0] ^= 0xFF;
        var truncated = new byte[16];
        Check(!AnimationBinary.TryFromBytes(badMagic, out _, out _, out _) && !AnimationBinary.TryFromBytes(truncated, out _, out _, out _) && !AnimationBinary.TryFromBytes(null, out _, out _, out _),
            "corrupted / truncated bytes are rejected without throwing");

        // Disk cache through SkeletalClipCache (compile -> write -> hit -> invalidate -> corrupt recovery)
        var clip = MakeClip("CacheClip", 0f, 30f, 1f);
        var (_, actor, _, bone) = BuildActor();
        var rig = SkeletalRig.Build(actor);
        string dir = Path.Combine(Path.GetTempPath(), "orion-animcache-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var c1 = SkeletalClipCache.LoadOrCompile(clip, rig.PathToJoint, 777UL, dir, "cacheclip", 4242UL, out bool fromCache1);
            string file = SkeletalClipCache.CacheFilePath(dir, "cacheclip", 777UL);
            bool fileExists = File.Exists(file);
            var c2 = SkeletalClipCache.LoadOrCompile(clip, rig.PathToJoint, 777UL, dir, "cacheclip", 4242UL, out bool fromCache2);
            Check(c1 != null && !fromCache1 && fileExists && c2 != null && fromCache2, $"disk cache writes <clip>_<skeleton>.animc and hits on the next request (file {Path.GetFileName(file)})");
            var c3 = SkeletalClipCache.LoadOrCompile(clip, rig.PathToJoint, 777UL, dir, "cacheclip", 9999UL, out bool fromCache3);
            Check(c3 != null && !fromCache3, "changing the source stamp invalidates the cached artifact and recompiles");
            File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
            var c4 = SkeletalClipCache.LoadOrCompile(clip, rig.PathToJoint, 777UL, dir, "cacheclip", 9999UL, out bool fromCache4);
            var c5 = SkeletalClipCache.LoadOrCompile(clip, rig.PathToJoint, 777UL, dir, "cacheclip", 9999UL, out bool fromCache5);
            Check(c4 != null && !fromCache4 && c5 != null && fromCache5, "corrupted cache files fall back to recompiling and are repaired");
            if (c2 != null)
            {
                var poseA = new LocalPose(rig.JointCount); var poseB = new LocalPose(rig.JointCount);
                poseA.CopyFrom(rig.Skeleton.RestPose); poseB.CopyFrom(rig.Skeleton.RestPose);
                SamplingJob.Run(c1, 0.37f, poseA); SamplingJob.Run(c2, 0.37f, poseB);
                Check(quatAngle(poseA.Rotations[1], poseB.Rotations[1]) < 0.02f, "cache hit produces the same sampled pose as the fresh compile");
                _ = bone;
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void TestAssetDatabaseEndToEnd()
    {
        Section("End-to-end: .controller asset + AnimationSystem + disk cache");
        string tempRoot = Path.Combine(Path.GetTempPath(), "orion-animctrl-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempRoot, "Assets"));
        try
        {
            AssetDatabase.Initialize(tempRoot);
            var idleClip = MakeConstantClip("Idle", 30f, 1f);
            var fastClip = MakeConstantClip("Fast", 90f, 1f);
            var idleEntry = AssetDatabase.CreateAnimation("Assets/Idle.anim", idleClip);
            var fastEntry = AssetDatabase.CreateAnimation("Assets/Fast.anim", fastClip);

            var ctrl = new AnimatorControllerData { Name = "TestCtrl", DefaultState = "Idle" };
            ctrl.AddParameter(ControllerParameterType.Float, "Speed");
            ctrl.States.Add(ClipState("Idle", idleEntry.Guid));
            ctrl.States.Add(ClipState("Fast", fastEntry.Guid));
            var tr = ctrl.AddTransition("Idle", "Fast");
            tr.Conditions.Add(new ControllerCondition { Parameter = "Speed", Mode = ControllerConditionMode.Greater, Threshold = 0.5f });
            tr.Duration = 0.2f;
            var ctrlEntry = AssetDatabase.CreateController("Assets/Test.controller", ctrl);
            Check(ctrlEntry != null && ctrlEntry.Kind == AssetKind.Controller && AssetDatabase.LoadController(ctrlEntry.Guid) != null,
                ".controller asset is created, typed as AnimatorController and reloads from disk");

            var (scene, actor, _, bone) = BuildActor();
            actor.GameObject.AddComponent(new Animator { ControllerGuid = ctrlEntry.Guid, PlayOnAwake = true });
            scene.AssignSceneRecursive(actor.GameObject);
            var sys = new AnimationSystem();
            sys.Update(scene, 0.1f, true);
            var rt = sys.GetRuntime(actor.GameObject.GetComponent<Animator>());
            float idleAngle = Quaternion.Angle(Quaternion.identity, bone.LocalRotation);
            Check(rt.HasController && rt.CurrentStateName == "Idle" && MathF.Abs(idleAngle - 30f) < 1f,
                $"AnimationSystem drives an Animator through its .controller asset (state {rt.CurrentStateName}, bone {idleAngle:F1} deg)");
            rt.SetFloat("Speed", 1f);
            sys.Update(scene, 0.05f, true);
            Check(rt.CurrentStateName == "Fast" && rt.ControllerRuntime.IsInTransition, "controller parameters trigger a crossfade inside Play-mode updates");
            for (int i = 0; i < 10; i++) sys.Update(scene, 0.05f, true);
            float fastAngle = Quaternion.Angle(Quaternion.identity, bone.LocalRotation);
            Check(!rt.ControllerRuntime.IsInTransition && MathF.Abs(fastAngle - 90f) < 1f, $"crossfade completes and the Fast state drives the bone ({fastAngle:F1} deg)");

            string cacheDir = Path.Combine(tempRoot, "Library", "Artifacts", "AnimCache");
            int files = Directory.Exists(cacheDir) ? Directory.GetFiles(cacheDir, "*.animc").Length : 0;
            Check(files >= 1, $"compiling clips through the rig wrote binary artifacts into Library/Artifacts/AnimCache ({files} file(s))");

            // A fresh player on a new actor instance must hit the on-disk artifact instead of recompiling.
            var (scene2, actor2, _, _) = BuildActor();
            var player = SkeletalClipPlayer.Build(actor2, AssetDatabase.LoadClip(idleEntry.Guid), idleEntry.Guid);
            Check(player != null && player.CompiledFromDiskCache, "a new SkeletalClipPlayer reuses the cached .animc artifact (no recompile)");
            _ = scene2;
        }
        finally
        {
            AssetDatabase.Shutdown();
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    // ---- helpers
    static float Dist(Vector3 a, Vector3 b) => (a - b).magnitude;
    static float quatAngle(Quaternion a, Quaternion b) => Quaternion.Angle(a, b);

    static Func<string, AnimationClipData> MakeResolver(params (string guid, AnimationClipData clip)[] entries)
    {
        var map = entries.ToDictionary(e => e.guid, e => e.clip);
        return guid => map.TryGetValue(guid, out var c) ? c : null;
    }
}
