using Orion;
using Orion.Physics;

namespace Orion.AnimationCore.Tests;

internal static class PhysicsRayTests
{
    static void Check(bool cond, string name) => Program._check(cond, name);

    public static void Run()
    {
        Console.WriteLine("== PhysicsWorld raycast (BEPU) ==");
        var scene = new Scene();
        var ground = scene.CreateGameObject("Ground");
        ground.Transform.LocalPosition = new Vector3(0f, 0.25f, 0f);
        var box = ground.AddComponent<BoxCollider>(); box.Size = new Vector3(4f, 0.5f, 4f); // top at y = 0.5
        var ball = scene.CreateGameObject("Ball");
        ball.Transform.LocalPosition = new Vector3(3f, 1f, 0f);
        var sc = ball.AddComponent<SphereCollider>(); sc.Radius = 0.5f;
        var world = new PhysicsWorld();
        try
        {
            world.Build(scene);
            bool hitGround = world.Raycast(new Vector3(0f, 3f, 0f), Vector3.down, 10f, out var gh);
            Check(hitGround && gh.GameObject == ground && MathF.Abs(gh.Point.y - 0.5f) < 1e-3f && MathF.Abs(gh.Distance - 2.5f) < 1e-3f && gh.Normal.y > 0.99f,
                $"BEPU raycast hits static box colliders with point/normal/distance ({gh.Point}, d {gh.Distance:F3}, n {gh.Normal})");
            bool hitBall = world.Raycast(new Vector3(3f, 4f, 0f), Vector3.down, 10f, out var bh);
            Check(hitBall && bh.GameObject == ball && MathF.Abs(bh.Point.y - 1.5f) < 1e-2f, $"BEPU raycast hits sphere colliders (y {bh.Point.y:F3})");
            bool filtered = world.Raycast(new Vector3(0f, 3f, 0f), Vector3.down, 10f, out _, go => go != ground);
            bool missed = world.Raycast(new Vector3(0f, 3f, 0f), Vector3.up, 10f, out _);
            Check(!filtered && !missed, "BEPU raycast honours the ignore filter and direction");
            bool masked = world.Raycast(new Vector3(0f, 3f, 0f), Vector3.down, 10f, out _, null, 1 << 1);
            Check(!masked, "BEPU raycast honours the layer mask");
        }
        finally { world.Dispose(); }
    }
}
