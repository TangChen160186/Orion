using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuPhysics.Trees;
using BepuUtilities;
using BepuUtilities.Memory;
using SnVec3 = System.Numerics.Vector3;
using SnQuat = System.Numerics.Quaternion;

namespace Orion.Physics;

public struct NarrowPhaseCallbacks : INarrowPhaseCallbacks
{
    public float Friction;
    public float MaximumRecoveryVelocity;
    public SpringSettings Spring;

    public void Initialize(Simulation simulation) { }
    public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin) => true;
    public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

    public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
        where TManifold : unmanaged, IContactManifold<TManifold>
    {
        pairMaterial.FrictionCoefficient = Friction;
        pairMaterial.MaximumRecoveryVelocity = MaximumRecoveryVelocity;
        pairMaterial.SpringSettings = Spring;
        return true;
    }

    public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => true;
    public void Dispose() { }
}

public struct PoseIntegratorCallbacks : IPoseIntegratorCallbacks
{
    public SnVec3 Gravity;
    Vector3Wide _gravityDt;
    public AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
    public bool AllowSubstepsForUnconstrainedBodies => false;
    public bool IntegrateVelocityForKinematics => false;

    public void Initialize(Simulation simulation) { }
    public void PrepareForIntegration(float dt) => _gravityDt = Vector3Wide.Broadcast(Gravity * dt);
    public void IntegrateVelocity(Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide localInertia, Vector<int> integrationMask, int workerIndex, Vector<float> dt, ref BodyVelocityWide velocity)
    {
        Vector3Wide.Add(velocity.Linear, _gravityDt, out velocity.Linear);
    }
}

public struct RaycastHit
{
    public GameObject GameObject;
    public Vector3 Point;
    public Vector3 Normal;
    public float Distance;
}

/// <summary>BEPUphysics v2 wrapper: builds bodies from scene components, steps the simulation and writes poses back.</summary>
public sealed class PhysicsWorld
{
    BufferPool _pool;
    Simulation _simulation;
    bool _built;
    public Vector3 Gravity = new(0, -9.81f, 0);
    public float FixedDeltaTime = 1f / 60f;
    public float Accumulator;

    sealed class BodyBinding
    {
        public GameObject GameObject;
        public BodyHandle Handle;
        public Rigidbody Rigidbody;
        public bool IsDynamic;
    }
    readonly List<BodyBinding> _bodies = new();
    readonly Dictionary<BodyHandle, GameObject> _bodyObjects = new();
    readonly Dictionary<StaticHandle, GameObject> _statics = new();

    public int BodyCount => _bodies.Count;
    public int DynamicCount => _bodies.Count(b => b.IsDynamic);
    public bool IsBuilt => _built;

    public void Build(Scene scene)
    {
        _pool?.Clear();
        _pool = new BufferPool();
        _bodies.Clear();
        _bodyObjects.Clear();
        _statics.Clear();
        var callbacks = new NarrowPhaseCallbacks { Friction = 0.9f, MaximumRecoveryVelocity = 2f, Spring = new SpringSettings(30f, 1.5f) };
        var integrator = new PoseIntegratorCallbacks { Gravity = new SnVec3(Gravity.x, Gravity.y, Gravity.z) };
        _simulation = Simulation.Create(_pool, callbacks, integrator, new SolveDescription(velocityIterationCount: 4, substepCount: 1));

        foreach (var go in scene.AllGameObjects().ToArray())
        {
            if (!go.ActiveInHierarchy) continue;
            var rb = go.GetComponent<Rigidbody>();
            var col = go.GetComponent<Collider>();
            if (col == null) continue;

            Vector3 pos = go.Transform.Position; Quaternion rot = go.Transform.Rotation; Vector3 scale = go.Transform.LossyScale;
            float mass = rb != null ? Mathf.Max(0.01f, rb.Mass) : 1f;
            if (!CreateShape(col, go, scale, mass, out var shape, out var inertia)) continue;

            var pose = new RigidPose(new SnVec3(pos.x, pos.y, pos.z), new SnQuat(rot.x, rot.y, rot.z, rot.w));
            if (rb != null && !rb.IsKinematic)
            {
                var bodyDesc = BodyDescription.CreateDynamic(pose, inertia, new CollidableDescription(shape, 0.1f), new BodyActivityDescription(0.01f));
                var handle = _simulation.Bodies.Add(bodyDesc);
                _bodies.Add(new BodyBinding { GameObject = go, Handle = handle, Rigidbody = rb, IsDynamic = true });
                _bodyObjects[handle] = go;
            }
            else if (rb != null && rb.IsKinematic)
            {
                var bodyDesc = BodyDescription.CreateKinematic(pose, new CollidableDescription(shape, 0.1f), new BodyActivityDescription(0.01f));
                var handle = _simulation.Bodies.Add(bodyDesc);
                _bodies.Add(new BodyBinding { GameObject = go, Handle = handle, Rigidbody = rb, IsDynamic = false });
                _bodyObjects[handle] = go;
            }
            else
            {
                var sh = _simulation.Statics.Add(new StaticDescription(pose.Position, pose.Orientation, shape));
                _statics[sh] = go;
            }
        }
        _built = true;
    }

    bool CreateShape(Collider col, GameObject go, Vector3 scale, float mass, out TypedIndex shape, out BodyInertia inertia)
    {
        shape = default; inertia = default;
        float sx = MathF.Abs(scale.x), sy = MathF.Abs(scale.y), sz = MathF.Abs(scale.z);
        switch (col)
        {
            case BoxCollider bc:
                {
                    var box = new Box(MathF.Max(0.01f, bc.Size.x * sx), MathF.Max(0.01f, bc.Size.y * sy), MathF.Max(0.01f, bc.Size.z * sz));
                    inertia = box.ComputeInertia(mass);
                    shape = _simulation.Shapes.Add(box);
                    return true;
                }
            case SphereCollider sc:
                {
                    var sphere = new Sphere(MathF.Max(0.01f, sc.Radius * MathF.Max(sx, MathF.Max(sy, sz))));
                    inertia = sphere.ComputeInertia(mass);
                    shape = _simulation.Shapes.Add(sphere);
                    return true;
                }
            case CapsuleCollider cc:
                {
                    float r = cc.Radius * MathF.Max(sx, sz);
                    float h = MathF.Max(cc.Height * sy - r * 2f, 0.01f);
                    var cap = new Capsule(r, h);
                    inertia = cap.ComputeInertia(mass);
                    shape = _simulation.Shapes.Add(cap);
                    return true;
                }
            case MeshCollider mc:
                {
                    var mesh = Assets.AssetDatabase.LoadMesh(mc.MeshGuid);
                    if (mesh == null) return false;
                    var points = new List<SnVec3>(mesh.Vertices.Length);
                    foreach (var v in mesh.Vertices) points.Add(new SnVec3(v.Position.x, v.Position.y, v.Position.z));
                    var hull = new ConvexHull(points.ToArray(), _simulation.BufferPool, out _);
                    inertia = hull.ComputeInertia(mass);
                    shape = _simulation.Shapes.Add(hull);
                    hull.Dispose(_simulation.BufferPool);
                    return true;
                }
        }
        return false;
    }

    public void Step(float dt, Scene scene)
    {
        if (!_built || _simulation == null) return;
        Accumulator += MathF.Min(dt, 0.1f);
        int steps = 0;
        while (Accumulator >= FixedDeltaTime && steps < 4)
        {
            foreach (var b in _bodies)
            {
                if (b.IsDynamic || b.Rigidbody == null) continue;
                var br = _simulation.Bodies.GetBodyReference(b.Handle);
                var p = b.GameObject.Transform.Position; var r = b.GameObject.Transform.Rotation;
                br.Pose.Position = new SnVec3(p.x, p.y, p.z);
                br.Pose.Orientation = new SnQuat(r.x, r.y, r.z, r.w);
                br.Awake = true;
            }
            _simulation.Timestep(FixedDeltaTime);
            Accumulator -= FixedDeltaTime;
            steps++;
        }
        SyncToScene();
    }

    public void SyncToScene()
    {
        foreach (var b in _bodies)
        {
            if (!b.IsDynamic || b.GameObject == null || b.GameObject.IsDestroyed) continue;
            var br = _simulation.Bodies.GetBodyReference(b.Handle);
            if (!br.Awake) continue;
            var p = br.Pose.Position; var o = br.Pose.Orientation;
            b.GameObject.Transform.Position = new Vector3(p.X, p.Y, p.Z);
            b.GameObject.Transform.Rotation = new Quaternion(o.X, o.Y, o.Z, o.W);
        }
    }

    public void ApplyImpulse(GameObject go, Vector3 impulse)
    {
        foreach (var b in _bodies)
        {
            if (b.GameObject != go) continue;
            var br = _simulation.Bodies.GetBodyReference(b.Handle);
            br.Awake = true;
            float invMass = 1f / MathF.Max(0.01f, b.Rigidbody?.Mass ?? 1f);
            br.Velocity.Linear += new SnVec3(impulse.x, impulse.y, impulse.z) * invMass;
        }
    }

    GameObject ResolveCollidable(CollidableReference c)
    {
        if (c.Mobility == CollidableMobility.Static) return _statics.TryGetValue(c.StaticHandle, out var s) ? s : null;
        return _bodyObjects.TryGetValue(c.BodyHandle, out var b) ? b : null;
    }

    struct PhysicsRayHandler : IRayHitHandler
    {
        public PhysicsWorld World;
        public Func<GameObject, bool> Filter;
        public float BestT;
        public bool Hit;
        public GameObject GameObject;
        public Vector3 Normal;

        public bool AllowTest(CollidableReference collidable)
        {
            var go = World?.ResolveCollidable(collidable);
            return go != null && (Filter == null || Filter(go));
        }
        public bool AllowTest(CollidableReference collidable, int childIndex) => true;
        public void OnRayHit(in RayData ray, ref float maximumT, float t, in SnVec3 normal, CollidableReference collidable, int childIndex)
        {
            if (t < BestT)
            {
                BestT = t; Hit = true;
                GameObject = World?.ResolveCollidable(collidable);
                Normal = new Vector3(normal.X, normal.Y, normal.Z);
                maximumT = t;
            }
        }
    }

    /// <summary>BEPU physics raycast against all built colliders. <paramref name="filter"/> can reject game objects
    /// (e.g. ignore the caster); <paramref name="layerMask"/> filters by GameObject.Layer (default all layers).</summary>
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out RaycastHit hit, Func<GameObject, bool> filter = null, int layerMask = ~0)
    {
        hit = default;
        if (!_built || _simulation == null || maxDistance <= 0f) return false;
        float len = direction.magnitude;
        if (len < 1e-8f) return false;
        Vector3 dir = direction / len;
        var handler = new PhysicsRayHandler
        {
            World = this, BestT = maxDistance,
            Filter = go => (layerMask & (1 << go.Layer)) != 0 && (filter == null || filter(go)),
        };
        _simulation.RayCast(new SnVec3(origin.x, origin.y, origin.z), new SnVec3(dir.x, dir.y, dir.z), maxDistance, ref handler, 0);
        if (!handler.Hit || handler.GameObject == null) return false;
        hit = new RaycastHit { GameObject = handler.GameObject, Point = origin + dir * handler.BestT, Normal = handler.Normal, Distance = handler.BestT };
        return true;
    }

    public void Dispose()
    {
        _simulation?.Dispose();
        _pool?.Clear();
        _simulation = null; _pool = null; _built = false; _bodies.Clear();
        _bodyObjects.Clear(); _statics.Clear();
    }
}
