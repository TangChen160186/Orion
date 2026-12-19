using Orion;
using Orion.Animation;
using Orion.AnimationCore;

namespace Orion.AnimationCore.Tests;

internal static class P2ConstraintTests
{
    static void Check(bool cond, string name) => Program._check(cond, name);
    static void Section(string name) => Console.WriteLine("== " + name + " ==");
    static float Dist(Vector3 a, Vector3 b) => (a - b).magnitude;

    static AnimationClipData MarkerClip()
    {
        var clip = new AnimationClipData { Name = "Idle", SampleRate = 30f, Loop = true };
        var tr = new SkeletonTrack { Path = "RootNode/Marker", Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
        tr.Times.Add(0f); tr.Values.Add(new Vector4(0, 0, 0, 1));
        tr.Times.Add(1f); tr.Values.Add(new Vector4(0, 0, 0, 1));
        clip.SkeletonTracks.Add(tr);
        return clip;
    }

    static GameObject AddGround(Scene scene, string name, Vector3 topCenter, float size = 6f, Quaternion? rot = null)
    {
        var go = scene.CreateGameObject(name);
        go.Transform.LocalPosition = new Vector3(topCenter.x, topCenter.y - 0.5f, topCenter.z);
        if (rot.HasValue) go.Transform.LocalRotation = rot.Value;
        var box = go.AddComponent<BoxCollider>(); box.Size = new Vector3(size, 1f, size);
        return go;
    }

    public static void Run()
    {
        Section("FABRIK / MultiBoneIKConstraint");
        var scene = new Scene();
        var actor = scene.CreateGameObject("Actor");
        var skel = scene.CreateGameObject("Skeleton", actor.Transform).Transform;
        var root = scene.CreateGameObject("RootNode", skel).Transform; root.LocalPosition = new Vector3(0f, 1f, 0f);
        scene.CreateGameObject("Marker", root);
        var j1 = scene.CreateGameObject("J1", root).Transform; j1.LocalPosition = new Vector3(0f, -0.4f, 0f);
        var j2 = scene.CreateGameObject("J2", j1).Transform; j2.LocalPosition = new Vector3(0f, -0.4f, 0f);
        var j3 = scene.CreateGameObject("J3", j2).Transform; j3.LocalPosition = new Vector3(0f, -0.4f, 0f);
        var j4 = scene.CreateGameObject("J4", j3).Transform; j4.LocalPosition = new Vector3(0f, -0.4f, 0f);
        var anim = actor.AddComponent<Animator>(); anim.PlayOnAwake = false;
        var rt = new AnimatorRuntime { Component = anim, Clip = MarkerClip(), Playing = false };
        rt.Sample(0f);
        Check(Dist(j1.Position, j4.Position) > 1.19f && MathF.Abs(j4.Position.y + 0.6f) < 5e-3f, $"straight chain rest pose (J1 {j1.Position}, J4 {j4.Position})");
        var mb = actor.AddComponent<MultiBoneIKConstraint>();
        mb.RootJoint = "RootNode/J1"; mb.TipJoint = "RootNode/J1/J2/J3/J4"; mb.TargetPosition = new Vector3(0.5f, 0.2f, 0.3f);
        mb.Iterations = 24; mb.Tolerance = 0.001f; mb.Weight = 1f;
        rt.Sample(0f);
        float err = Dist(j4.Position, new Vector3(0.5f, 0.2f, 0.3f));
        bool lengthsOk = MathF.Abs(Dist(j1.Position, j2.Position) - 0.4f) < 2e-2f && MathF.Abs(Dist(j2.Position, j3.Position) - 0.4f) < 2e-2f && MathF.Abs(Dist(j3.Position, j4.Position) - 0.4f) < 2e-2f;
        Check(err < 3e-2f && lengthsOk, $"MultiBoneIKConstraint (FABRIK) reaches the target with a 4-joint chain (error {err:F4}, lengths intact)");
        mb.Weight = 0f;
        rt.Sample(0f);
        Check(MathF.Abs(j4.Position.y + 0.6f) < 5e-3f, "FABRIK weight 0 restores the animated pose");
        mb.Weight = 1f;
        mb.TargetPosition = new Vector3(0f, 0.6f, 3f); // out of reach from J1 (0,0.6,0), reach = 1.2
        rt.Sample(0f);
        Check(MathF.Abs(j4.Position.z - 1.2f) < 3e-2f && MathF.Abs(j4.Position.x) < 1e-2f && MathF.Abs(j4.Position.y - 0.6f) < 3e-2f,
            $"out-of-reach FABRIK target extends the chain toward the target within its reach ({j4.Position})");
        var targetGo = scene.CreateGameObject("FabrikTarget"); targetGo.Transform.Position = new Vector3(0.3f, 0.3f, 0.4f);
        mb.TargetPath = "FabrikTarget"; mb.TargetPosition = Vector3.zero;
        rt.Sample(0f);
        Check(Dist(j4.Position, targetGo.Transform.Position) < 3e-2f, "MultiBoneIK can target a scene Transform path");

        Section("FootGrounder polish: pelvis lowering + foot rotation alignment");
        var scene2 = new Scene();
        var actor2 = scene2.CreateGameObject("Actor2");
        var skel2 = scene2.CreateGameObject("Skeleton", actor2.Transform).Transform;
        var root2 = scene2.CreateGameObject("RootNode", skel2).Transform; root2.LocalPosition = new Vector3(0f, 1.35f, 0f);
        var hips = scene2.CreateGameObject("Hips", root2).Transform; hips.LocalPosition = new Vector3(0f, 0f, 0f);
        var upper = scene2.CreateGameObject("UpperLeg", hips).Transform; upper.LocalPosition = new Vector3(0f, 0f, 0f);
        var lower = scene2.CreateGameObject("LowerLeg", upper).Transform; lower.LocalPosition = new Vector3(0f, -0.5f, 0f);
        var foot = scene2.CreateGameObject("Foot", lower).Transform; foot.LocalPosition = new Vector3(0f, -0.5f, 0f);
        scene2.CreateGameObject("Marker", root2);
        // Rest foot y = 1.35 - 1.0 = 0.35, leg length = 1.0. Ground at y = 0.05 -> needs a 0.30 pelvis drop to reach.
        AddGround(scene2, "Ground", new Vector3(0f, 0.05f, 0f));
        var anim2 = actor2.AddComponent<Animator>(); anim2.PlayOnAwake = false;
        var rtNoHip = new AnimatorRuntime { Component = anim2, Clip = MarkerClip(), Playing = false };
        var fgNoHip = actor2.AddComponent<FootGrounderConstraint>();
        fgNoHip.LeftFootJoint = "RootNode/Hips/UpperLeg/LowerLeg/Foot"; fgNoHip.SnapDistance = 0.5f; fgNoHip.RayUp = 0.6f; fgNoHip.RayLength = 1.6f; fgNoHip.MaxPelvisDrop = 0.4f;
        rtNoHip.Sample(0f);
        float noHipFootY = foot.Position.y;
        Check(noHipFootY > 0.2f, $"without a HipJoint the unreachable ground cannot be reached by the leg ({noHipFootY:F3}, rest 0.35)");
        fgNoHip.HipJoint = "RootNode/Hips";
        rtNoHip.Sample(0f);
        float hipY = hips.Position.y, footY = foot.Position.y;
        Check(MathF.Abs(footY - 0.05f) < 2e-2f && MathF.Abs(hipY - 1.05f) < 2e-2f,
            $"pelvis lowering drops the hip subtree just enough for the leg to reach the ground (hip y {hipY:F3}, foot y {footY:F3})");
        fgNoHip.MaxPelvisDrop = 0.1f;
        rtNoHip.Sample(0f);
        Check(MathF.Abs(hips.Position.y - 1.25f) < 2e-2f && MathF.Abs(foot.Position.y - 0.25f) < 3e-2f,
            $"MaxPelvisDrop clamps the pelvis drop (hip y {hips.Position.y:F3} vs 1.25, foot y {foot.Position.y:F3} vs 0.25)");

        // Foot rotation alignment on a tilted ground box
        var scene3 = new Scene();
        var actor3 = scene3.CreateGameObject("Actor3");
        var skel3 = scene3.CreateGameObject("Skeleton", actor3.Transform).Transform;
        var root3 = scene3.CreateGameObject("RootNode", skel3).Transform; root3.LocalPosition = new Vector3(0f, 1.2f, 0f);
        scene3.CreateGameObject("Marker", root3);
        var u3 = scene3.CreateGameObject("UpperLeg", root3).Transform; u3.LocalPosition = Vector3.zero;
        var l3 = scene3.CreateGameObject("LowerLeg", u3).Transform; l3.LocalPosition = new Vector3(0f, -0.6f, 0f);
        var f3 = scene3.CreateGameObject("Foot", l3).Transform; f3.LocalPosition = new Vector3(0f, -0.6f, 0f);
        var tilt = Quaternion.Euler(0f, 0f, 20f);
        var tilted = AddGround(scene3, "Tilted", new Vector3(0f, 0.6f, 0f), 6f, Quaternion.identity);
        // Rotate around the box center, then query the actual hit normal under the foot.
        tilted.Transform.LocalRotation = tilt;
        var anim3 = actor3.AddComponent<Animator>(); anim3.PlayOnAwake = false;
        var rt3 = new AnimatorRuntime { Component = anim3, Clip = MarkerClip(), Playing = false };
        var grounder3 = actor3.AddComponent<FootGrounderConstraint>();
        grounder3.LeftFootJoint = "RootNode/UpperLeg/LowerLeg/Foot"; grounder3.SnapDistance = 0.8f; grounder3.RayUp = 1.0f; grounder3.RayLength = 2f;
        bool probe = SceneRaycast.Raycast(scene3, new Vector3(0f, 1.8f, 0f), Vector3.down, 5f, out var probeHit);
        rt3.Sample(0f);
        Vector3 upNoAlign = f3.Rotation * Vector3.up;
        Check(probe && Vector3.Dot(upNoAlign, probeHit.Normal) < 0.99f && f3.Position.y > 0.2f, $"tilted ground hit normal is sloped ({probeHit.Normal}) and FootRotationWeight=0 leaves the foot rotation unaligned");
        grounder3.FootRotationWeight = 1f;
        grounder3.FootUpAxis = Vector3.up;
        rt3.Sample(0f);
        Vector3 upAligned = f3.Rotation * Vector3.up;
        Check(Vector3.Dot(upAligned, probeHit.Normal) > 0.995f, $"FootRotationWeight=1 aligns the foot up axis to the ground normal (dot {Vector3.Dot(upAligned, probeHit.Normal):F4})");
        grounder3.FootRotationWeight = 0.5f;
        rt3.Sample(0f);
        float halfDot = Vector3.Dot(f3.Rotation * Vector3.up, probeHit.Normal);
        float noAlignDot = Vector3.Dot(upNoAlign, probeHit.Normal);
        Check(halfDot > noAlignDot + 0.02f && halfDot < 0.999f, $"FootRotationWeight=0.5 applies partial slope alignment (dot {noAlignDot:F3} -> {halfDot:F3} -> 1.0)");

        Section("SpringBoneConstraint (secondary motion)");
        var sScene = new Scene();
        var sActor = sScene.CreateGameObject("Actor");
        var sSkel = sScene.CreateGameObject("Skeleton", sActor.Transform).Transform;
        var sRoot = sScene.CreateGameObject("RootNode", sSkel).Transform; sRoot.LocalPosition = new Vector3(0f, 1f, 0f);
        sScene.CreateGameObject("Marker", sRoot);
        var b1 = sScene.CreateGameObject("B1", sRoot).Transform; b1.LocalPosition = new Vector3(0.4f, 0f, 0f);
        var b2 = sScene.CreateGameObject("B2", b1).Transform; b2.LocalPosition = new Vector3(0.4f, 0f, 0f);
        var b3 = sScene.CreateGameObject("B3", b2).Transform; b3.LocalPosition = new Vector3(0.4f, 0f, 0f);
        var sAnim = sActor.AddComponent<Animator>(); sAnim.PlayOnAwake = true;
        var sRt = new AnimatorRuntime { Component = sAnim, Clip = MarkerClip(), Playing = false };
        sRt.Update(1f / 60f, true); sRt.Evaluate();
        float restTipX = b3.Position.x;
        var sb = sActor.AddComponent<SpringBoneConstraint>();
        sb.TipJoint = "RootNode/B1/B2/B3"; sb.BoneCount = 3; sb.Stiffness = 0.1f; sb.Damping = 0.8f; sb.Gravity = 0f; sb.Weight = 1f;
        sRt.Update(1f / 60f, true); sRt.Evaluate(); // initialize spring at the rest pose
        sActor.Transform.LocalPosition = new Vector3(3f, 0f, 0f);
        sRt.Update(1f / 60f, true); sRt.Evaluate();
        float lagTipX = b3.Position.x, targetTipX = 4.2f;
        bool springLengths = MathF.Abs(Dist(b1.Position, b2.Position) - 0.4f) < 3e-2f && MathF.Abs(Dist(b2.Position, b3.Position) - 0.4f) < 3e-2f;
        Check(lagTipX < targetTipX - 0.8f && lagTipX > 1.0f && springLengths, $"chain tip lags behind after a sudden root move and bone lengths are preserved (tip x {lagTipX:F2} vs animated {targetTipX:F2})");
        for (int i = 0; i < 120; i++) { sRt.Update(1f / 60f, true); sRt.Evaluate(); }
        float settledTipX = b3.Position.x;
        Check(MathF.Abs(settledTipX - targetTipX) < 0.2f, $"spring chain catches up to the animated pose when the root stops (tip x {settledTipX:F2} vs {targetTipX:F2})");
        sb.Weight = 0f;
        sRt.Update(1f / 60f, true); sRt.Evaluate();
        Check(MathF.Abs(b3.Position.x - targetTipX) < 5e-2f, $"Weight 0 disables the spring chain and snaps to the animation (tip x {b3.Position.x:F2})");
        _ = restTipX;

        // gravity sag
        var gScene = new Scene();
        var gActor = gScene.CreateGameObject("Actor");
        var gSkel = gScene.CreateGameObject("Skeleton", gActor.Transform).Transform;
        var gRoot = gScene.CreateGameObject("RootNode", gSkel).Transform; gRoot.LocalPosition = new Vector3(0f, 1f, 0f);
        gScene.CreateGameObject("Marker", gRoot);
        var gb1 = gScene.CreateGameObject("B1", gRoot).Transform; gb1.LocalPosition = new Vector3(0.4f, 0f, 0f);
        var gb2 = gScene.CreateGameObject("B2", gb1).Transform; gb2.LocalPosition = new Vector3(0.4f, 0f, 0f);
        var gb3 = gScene.CreateGameObject("B3", gb2).Transform; gb3.LocalPosition = new Vector3(0.4f, 0f, 0f);
        var gAnim = gActor.AddComponent<Animator>(); gAnim.PlayOnAwake = true;
        var gRt = new AnimatorRuntime { Component = gAnim, Clip = MarkerClip(), Playing = false };
        var gsb = gActor.AddComponent<SpringBoneConstraint>();
        gsb.TipJoint = "RootNode/B1/B2/B3"; gsb.BoneCount = 3; gsb.Stiffness = 0.04f; gsb.Damping = 0.95f; gsb.Gravity = 2f; gsb.Weight = 1f;
        float startY = gb3.Position.y;
        for (int i = 0; i < 150; i++) { gRt.Update(1f / 60f, true); gRt.Evaluate(); }
        Check(gb3.Position.y < startY - 0.08f && MathF.Abs(Dist(gb1.Position, gb2.Position) - 0.4f) < 3e-2f && MathF.Abs(Dist(gb2.Position, gb3.Position) - 0.4f) < 3e-2f,
            $"gravity makes the spring chain sag while preserving bone lengths (tip y {gb3.Position.y:F3} vs rest {startY:F3})");

        Section("RagdollConstraint (procedural physics ragdoll)");
        var rScene = new Scene();
        var rActor = rScene.CreateGameObject("Actor");
        var rSkel = rScene.CreateGameObject("Skeleton", rActor.Transform).Transform;
        var rRoot = rScene.CreateGameObject("RootNode", rSkel).Transform; rRoot.LocalPosition = new Vector3(0f, 1.2f, 0f);
        var rTorso = rScene.CreateGameObject("Torso", rRoot).Transform; rTorso.LocalPosition = new Vector3(0.08f, -0.4f, 0f);
        var rLeg = rScene.CreateGameObject("Leg", rTorso).Transform; rLeg.LocalPosition = new Vector3(-0.14f, -0.4f, 0.03f);
        var rFoot = rScene.CreateGameObject("Foot", rLeg).Transform; rFoot.LocalPosition = new Vector3(0.06f, -0.4f, -0.04f);
        rScene.CreateGameObject("Marker", rRoot);
        AddGround(rScene, "Ground", new Vector3(0f, 0f, 0f));
        var rAnim = rActor.AddComponent<Animator>(); rAnim.PlayOnAwake = true;
        var rRt = new AnimatorRuntime { Component = rAnim, Clip = MarkerClip(), Playing = false };
        var rag = rActor.AddComponent<RagdollConstraint>();
        rag.RootJoint = ""; rag.Blend = 0f; rag.CollisionRadius = 0.1f; rag.Iterations = 6; rag.RayUp = 1f; rag.RayLength = 5f; rag.Damping = 0.98f;
        for (int i = 0; i < 30; i++) { rRt.Update(1f / 60f, true); rRt.Evaluate(); }
        Check(MathF.Abs(rRoot.Position.y - 1.2f) < 1e-3f, $"ragdoll Blend=0 keeps the animated pose (root y {rRoot.Position.y:F3})");
        rag.Blend = 1f;
        for (int i = 0; i < 120; i++) { rRt.Update(1f / 60f, true); rRt.Evaluate(); }
        float ry = rRoot.Position.y, ty = rTorso.Position.y, fy = rFoot.Position.y;
        bool aboveGround = ry >= 0.08f && ty >= 0.08f && fy >= 0.08f;
        Check(ry < 0.6f && aboveGround, $"ragdoll Blend=1 collapses under gravity onto the collider ground (root y {ry:F3}, torso {ty:F3}, foot {fy:F3})");
        bool collapsed = MathF.Sqrt((rRoot.Position.x - rFoot.Position.x) * (rRoot.Position.x - rFoot.Position.x) + (rRoot.Position.z - rFoot.Position.z) * (rRoot.Position.z - rFoot.Position.z)) > 0.15f;
        Check(collapsed, $"ragdoll chain folds onto the ground instead of staying vertical (root-foot horizontal distance {MathF.Sqrt((rRoot.Position.x - rFoot.Position.x) * (rRoot.Position.x - rFoot.Position.x) + (rRoot.Position.z - rFoot.Position.z) * (rRoot.Position.z - rFoot.Position.z)):F3})");
        rag.Blend = 0f;
        rRt.Update(1f / 60f, true); rRt.Evaluate();
        Check(MathF.Abs(rRoot.Position.y - 1.2f) < 1e-3f, "setting Blend back to 0 restores the animated pose");

        // Serialization round trip for the new components
        var serScene = new Scene();
        var serActor = serScene.CreateGameObject("Actor");
        var smb = serActor.AddComponent<MultiBoneIKConstraint>(); smb.RootJoint = "A"; smb.TipJoint = "D"; smb.TargetPath = "T"; smb.TargetPosition = new Vector3(1, 2, 3); smb.Iterations = 7; smb.Tolerance = 0.01f; smb.Weight = 0.5f;
        var ssb = serActor.AddComponent<SpringBoneConstraint>(); ssb.TipJoint = "X/Y"; ssb.BoneCount = 4; ssb.Stiffness = 0.3f; ssb.Damping = 0.8f; ssb.Gravity = 0.5f; ssb.GravityDirection = new Vector3(0, -1, 0.2f); ssb.Weight = 0.7f;
        var srg = serActor.AddComponent<RagdollConstraint>(); srg.RootJoint = "H"; srg.Blend = 0.6f; srg.Gravity = new Vector3(0, -5, 0); srg.Damping = 0.9f; srg.Iterations = 3; srg.CollideGround = false; srg.CollisionRadius = 0.25f; srg.RayUp = 1.2f; srg.RayLength = 4f; srg.LayerMask = 2;
        var loaded = SceneSerializer.Load(SceneSerializer.Save(serScene), null)?.Find("Actor");
        var lmb = loaded?.GetComponent<MultiBoneIKConstraint>(); var lsb = loaded?.GetComponent<SpringBoneConstraint>(); var lrg = loaded?.GetComponent<RagdollConstraint>();
        Check(lmb != null && lmb.RootJoint == "A" && lmb.TipJoint == "D" && lmb.TargetPath == "T" && lmb.Iterations == 7 && MathF.Abs(lmb.Tolerance - 0.01f) < 1e-5f
            && lsb != null && lsb.TipJoint == "X/Y" && lsb.BoneCount == 4 && MathF.Abs(lsb.Stiffness - 0.3f) < 1e-5f && MathF.Abs(lsb.Gravity - 0.5f) < 1e-5f && MathF.Abs(lsb.Weight - 0.7f) < 1e-5f
            && lrg != null && lrg.RootJoint == "H" && MathF.Abs(lrg.Blend - 0.6f) < 1e-5f && MathF.Abs(lrg.CollisionRadius - 0.25f) < 1e-5f && !lrg.CollideGround && lrg.LayerMask == 2,
            "SceneSerializer round trips MultiBoneIKConstraint / SpringBoneConstraint / RagdollConstraint fields");
    }
}
