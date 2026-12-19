using Orion;
using Orion.Animation;
using Orion.AnimationCore;

namespace Orion.AnimationCore.Tests;

internal static class GrounderTests
{
    static void Check(bool cond, string name) => Program._check(cond, name);
    static void Section(string name) => Console.WriteLine("== " + name + " ==");
    static float Dist(Vector3 a, Vector3 b) => (a - b).magnitude;

    static AnimationClipData MakeMarkerClip()
    {
        var clip = new AnimationClipData { Name = "Idle", SampleRate = 30f, Loop = true };
        var tr = new SkeletonTrack { Path = "RootNode/Marker", Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
        tr.Times.Add(0f); tr.Values.Add(new Vector4(0, 0, 0, 1));
        tr.Times.Add(1f); tr.Values.Add(new Vector4(0, 0, 0, 1));
        clip.SkeletonTracks.Add(tr);
        return clip;
    }

    static GameObject AddGround(Scene scene, string name, Vector3 topCenter, float sizeX = 2f, float height = 1f, int layer = 0)
    {
        var go = scene.CreateGameObject(name);
        go.Layer = layer;
        go.Transform.LocalPosition = new Vector3(topCenter.x, topCenter.y - height * 0.5f, topCenter.z);
        var box = go.AddComponent<BoxCollider>(); box.Size = new Vector3(sizeX, height, sizeX);
        return go;
    }

    public static void Run()
    {
        Section("SceneRaycast (BoxCollider OBB)");
        var rScene = new Scene();
        var boxGo = AddGround(rScene, "Slab", new Vector3(0f, 0.25f, 0f), 2f, 1f);
        bool hitOk = SceneRaycast.Raycast(rScene, new Vector3(0.2f, 2f, 0.1f), Vector3.down, 5f, out var hit);
        Check(hitOk && hit.GameObject == boxGo && MathF.Abs(hit.Point.y - 0.25f) < 1e-4f && MathF.Abs(hit.Distance - 1.75f) < 1e-4f && hit.Normal.y > 0.99f,
            $"downward ray hits the collider top (point {hit.Point}, distance {hit.Distance:F3}, normal {hit.Normal})");
        bool missDir = SceneRaycast.Raycast(rScene, new Vector3(0.2f, 2f, 0.1f), Vector3.up, 5f, out _);
        bool missSide = SceneRaycast.Raycast(rScene, new Vector3(5f, 2f, 0f), Vector3.down, 5f, out _);
        bool ignoreHit = SceneRaycast.Raycast(rScene, new Vector3(0f, 2f, 0f), Vector3.down, 5f, out _, ignore: boxGo);
        Check(!missDir && !missSide && !ignoreHit, "rays pointing away / outside collider / ignoring the collider do not hit");
        boxGo.Layer = 1;
        bool layerBlocked = SceneRaycast.Raycast(rScene, new Vector3(0f, 2f, 0f), Vector3.down, 5f, out _, layerMask: 1);
        bool layerAllowed = SceneRaycast.Raycast(rScene, new Vector3(0f, 2f, 0f), Vector3.down, 5f, out _, layerMask: 1 << 1);
        Check(!layerBlocked && layerAllowed, "layerMask filters colliders by GameObject layer");
        // Rotated box: rotate 45 degrees around Z and shoot down at the original edge (now outside) and near the center
        boxGo.Layer = 0;
        boxGo.Transform.LocalRotation = Quaternion.Euler(0f, 0f, 45f);
        // rotated 45 deg around Z the box spans x = +/- (1*cos45 + 0.5*sin45) = +/-1.06, so x = 1.2 is outside
        bool rotatedMiss = SceneRaycast.Raycast(rScene, new Vector3(1.2f, 2f, 0f), Vector3.down, 5f, out _);
        bool rotatedHit = SceneRaycast.Raycast(rScene, new Vector3(0.2f, 2f, 0f), Vector3.down, 5f, out var rh);
        Check(!rotatedMiss && rotatedHit && rh.Normal.magnitude > 0.99f, "raycast honours rotated (OBB) colliders");
        var sphereGo = new GameObject("Ball"); rScene.RegisterRoot(sphereGo); sphereGo.Transform.LocalPosition = new Vector3(5f, 1f, 0f);
        sphereGo.AddComponent<SphereCollider>().Radius = 0.5f;
        bool sphereHit = SceneRaycast.Raycast(rScene, new Vector3(5f, 3f, 0f), Vector3.down, 5f, out var sh);
        Check(sphereHit && sh.GameObject == sphereGo && MathF.Abs(sh.Point.y - 1.5f) < 1e-3f && MathF.Abs(sh.Distance - 1.5f) < 1e-3f, $"sphere colliders are supported (hit y {sh.Point.y:F3}, dist {sh.Distance:F3})");

        Section("FootGrounderConstraint: two feet on different heights, offset/weight/layers");
        var scene = new Scene();
        var actor = scene.CreateGameObject("Actor");
        var skel = scene.CreateGameObject("Skeleton", actor.Transform).Transform;
        var rootNode = scene.CreateGameObject("RootNode", skel).Transform; rootNode.LocalPosition = new Vector3(0f, 1.2f, 0f);
        scene.CreateGameObject("Marker", rootNode);
        var upperL = scene.CreateGameObject("UpperLeg.L", rootNode).Transform; upperL.LocalPosition = new Vector3(-2f, 0f, 0f);
        var lowerL = scene.CreateGameObject("LowerLeg.L", upperL).Transform; lowerL.LocalPosition = new Vector3(0f, -0.6f, 0f);
        var footL = scene.CreateGameObject("Foot.L", lowerL).Transform; footL.LocalPosition = new Vector3(0f, -0.6f, 0f);
        var upperR = scene.CreateGameObject("UpperLeg.R", rootNode).Transform; upperR.LocalPosition = new Vector3(2f, 0f, 0f);
        var lowerR = scene.CreateGameObject("LowerLeg.R", upperR).Transform; lowerR.LocalPosition = new Vector3(0f, -0.6f, 0f);
        var footR = scene.CreateGameObject("Foot.R", lowerR).Transform; footR.LocalPosition = new Vector3(0f, -0.6f, 0f);
        var groundL = AddGround(scene, "GroundL", new Vector3(-2f, 0.1f, 0f));
        var groundR = AddGround(scene, "GroundR", new Vector3(2f, 0.5f, 0f));
        var animator = actor.AddComponent<Animator>(); animator.PlayOnAwake = false;
        var rt = new AnimatorRuntime { Component = animator, Clip = MakeMarkerClip(), Playing = false };
        rt.Sample(0f);
        float baseL = footL.Position.y, baseR = footR.Position.y;
        Check(MathF.Abs(baseL) < 5e-3f && MathF.Abs(baseR) < 5e-3f, $"rest pose feet sit at y=0 (left {baseL:F3}, right {baseR:F3})");

        var fg = actor.AddComponent<FootGrounderConstraint>();
        fg.LeftFootJoint = "RootNode/UpperLeg.L/LowerLeg.L/Foot.L";
        fg.RightFootJoint = "RootNode/UpperLeg.R/LowerLeg.R/Foot.R";
        fg.SnapDistance = 0.6f; fg.RayUp = 0.6f; fg.RayLength = 1.5f; fg.Weight = 1f; fg.LayerMask = 1;
        rt.Sample(0f);
        float ly = footL.Position.y, ry = footR.Position.y;
        bool reachL = MathF.Abs(ly - 0.1f) < 1e-2f && MathF.Abs(footL.Position.x + 2f) < 1e-2f;
        bool reachR = MathF.Abs(ry - 0.5f) < 1e-2f && MathF.Abs(footR.Position.x - 2f) < 1e-2f;
        bool lengths = MathF.Abs(Dist(upperL.Position, lowerL.Position) - 0.6f) < 2e-3f && MathF.Abs(Dist(lowerL.Position, footL.Position) - 0.6f) < 2e-3f
            && MathF.Abs(Dist(upperR.Position, lowerR.Position) - 0.6f) < 2e-3f && MathF.Abs(Dist(lowerR.Position, footR.Position) - 0.6f) < 2e-3f;
        Check(reachL && reachR && lengths, $"ground ray per foot raises each foot to its own ground height with IK and keeps leg lengths (left {ly:F3} vs 0.1, right {ry:F3} vs 0.5)");

        fg.FootOffset = 0.05f;
        rt.Sample(0f);
        Check(MathF.Abs(footL.Position.y - 0.15f) < 1e-2f && MathF.Abs(footR.Position.y - 0.55f) < 1e-2f,
            $"FootOffset adds clearance above the ground (left {footL.Position.y:F3}, right {footR.Position.y:F3})");
        fg.FootOffset = 0f;

        fg.Weight = 0.5f;
        rt.Sample(0f);
        Check(MathF.Abs(footL.Position.y - 0.05f) < 1e-2f && MathF.Abs(footR.Position.y - 0.25f) < 1e-2f,
            $"Weight scales the grounding correction (left {footL.Position.y:F3} vs 0.05, right {footR.Position.y:F3} vs 0.25)");
        fg.Weight = 0f;
        rt.Sample(0f);
        Check(MathF.Abs(footL.Position.y) < 5e-3f && MathF.Abs(footR.Position.y) < 5e-3f, "weight 0 disables the grounder");
        fg.Weight = 1f;

        groundL.Layer = 1; groundR.Layer = 1;
        rt.Sample(0f);
        Check(MathF.Abs(footL.Position.y) < 5e-3f && MathF.Abs(footR.Position.y) < 5e-3f, "LayerMask prevents hitting colliders on other layers (feet return to rest)");
        fg.LayerMask = 1 << 1;
        rt.Sample(0f);
        Check(MathF.Abs(footL.Position.y - 0.1f) < 1e-2f && MathF.Abs(footR.Position.y - 0.5f) < 1e-2f, "matching LayerMask grounds both feet again");
        fg.LayerMask = 1; groundL.Layer = 0; groundR.Layer = 0;
        fg.Enabled = false;
        rt.Sample(0f);
        Check(MathF.Abs(footL.Position.y) < 5e-3f, "a disabled foot grounder is ignored");
        fg.Enabled = true;

        // SnapDistance clamp: left foot is 0.1 below ground; with SnapDistance 0.05 only 0.05 is applied.
        fg.SnapDistance = 0.05f;
        rt.Sample(0f);
        Check(MathF.Abs(footL.Position.y - 0.05f) < 1e-2f, $"SnapDistance clamps the maximum vertical correction (left {footL.Position.y:F3} vs 0.05)");

        Section("FootGrounderConstraint: bent-leg down-snap and swing skip");
        var scene2 = new Scene();
        var actor2 = scene2.CreateGameObject("Actor2");
        var skel2 = scene2.CreateGameObject("Skeleton", actor2.Transform).Transform;
        var root2 = scene2.CreateGameObject("RootNode", skel2).Transform; root2.LocalPosition = new Vector3(0f, 1.2f, 0f);
        scene2.CreateGameObject("Marker", root2);
        var upper = scene2.CreateGameObject("UpperLeg", root2).Transform; upper.LocalPosition = new Vector3(0f, 0f, 0f); upper.LocalRotation = Quaternion.Euler(55f, 0f, 0f);
        var lower = scene2.CreateGameObject("LowerLeg", upper).Transform; lower.LocalPosition = new Vector3(0f, -0.6f, 0f); lower.LocalRotation = Quaternion.Euler(-110f, 0f, 0f);
        var foot = scene2.CreateGameObject("Foot", lower).Transform; foot.LocalPosition = new Vector3(0f, -0.6f, 0f);
        var anim2 = actor2.AddComponent<Animator>(); anim2.PlayOnAwake = false;
        var rt2 = new AnimatorRuntime { Component = anim2, Clip = MakeMarkerClip(), Playing = false };
        rt2.Sample(0f);
        float restY = foot.Position.y;
        Check(restY > 0.3f && Dist(upper.Position, foot.Position) < 1.18f, $"bent rest pose keeps the foot above the root's reach limit (rest foot y {restY:F3})");
        // ground 0.2 below the animated foot (within SnapDistance 0.3): pull the foot down
        var g2 = AddGround(scene2, "Ground2", new Vector3(0f, restY - 0.2f, 0f));
        var fg2 = actor2.AddComponent<FootGrounderConstraint>();
        fg2.LeftFootJoint = "RootNode/UpperLeg/LowerLeg/Foot"; fg2.SnapDistance = 0.3f; fg2.RayUp = 0.6f; fg2.RayLength = 1.6f;
        rt2.Sample(0f);
        Check(MathF.Abs(foot.Position.y - (restY - 0.2f)) < 1.5e-2f, $"ground within SnapDistance below the animated foot pulls the foot down ({foot.Position.y:F3} vs {restY - 0.2f:F3})");
        // ground 0.42 below: foot is above ground by more than SnapDistance (swing) -> skip, foot stays at its animated position
        g2.Transform.LocalPosition = new Vector3(0f, restY - 0.42f - 0.5f, 0f);
        rt2.Sample(0f);
        Check(MathF.Abs(foot.Position.y - restY) < 1.5e-2f, $"feet above the ground by more than SnapDistance are left alone (foot {foot.Position.y:F3} vs rest {restY:F3})");

        // Serialization round trip
        var sScene = new Scene();
        var sActor = sScene.CreateGameObject("Actor");
        var sFg = sActor.AddComponent<FootGrounderConstraint>();
        sFg.LeftFootJoint = "Root/Upper.L/Lower.L/Foot.L"; sFg.RightFootJoint = "Root/Upper.R/Lower.R/Foot.R"; sFg.FootOffset = 0.03f;
        sFg.SnapDistance = 0.4f; sFg.RayUp = 0.7f; sFg.RayLength = 1.8f; sFg.Weight = 0.75f; sFg.LayerMask = 3;
        var loaded = SceneSerializer.Load(SceneSerializer.Save(sScene), null);
        var fg2Loaded = loaded?.Find("Actor")?.GetComponent<FootGrounderConstraint>();
        Check(fg2Loaded != null && fg2Loaded.LeftFootJoint == "Root/Upper.L/Lower.L/Foot.L" && fg2Loaded.RightFootJoint == "Root/Upper.R/Lower.R/Foot.R"
            && MathF.Abs(fg2Loaded.FootOffset - 0.03f) < 1e-5f && MathF.Abs(fg2Loaded.SnapDistance - 0.4f) < 1e-5f && MathF.Abs(fg2Loaded.RayUp - 0.7f) < 1e-5f
            && MathF.Abs(fg2Loaded.RayLength - 1.8f) < 1e-5f && MathF.Abs(fg2Loaded.Weight - 0.75f) < 1e-5f && fg2Loaded.LayerMask == 3,
            "SceneSerializer round trips FootGrounderConstraint fields");
    }
}
