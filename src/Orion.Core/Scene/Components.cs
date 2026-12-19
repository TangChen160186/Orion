namespace Orion;

public enum LightType { Directional = 0, Point = 1, Spot = 2 }

public sealed class Camera : Component
{
    public float FieldOfView { get; set; } = 60f;
    public float NearClipPlane { get; set; } = 0.1f;
    public float FarClipPlane { get; set; } = 600f;
    public Color Background { get; set; } = Color.Hex(0x1B2430);
    public bool ClearSkybox { get; set; } = true;
    public float Exposure { get; set; } = 1.0f;
    public int Depth { get; set; } = 0;
    public bool IsSceneViewCamera { get; set; }
    public bool Orthographic { get; set; }
    public float OrthographicSize { get; set; } = 5f;

    public Vector3 Position => Transform.Position;
    public Vector3 Forward => Transform.Forward;
    public Vector3 Right => Transform.Right;
    public Vector3 Up => Transform.Up;
    public Matrix4x4 ViewMatrix => Matrix4x4.LookAt(Transform.Position, Transform.Position + Transform.Forward, Transform.Up);
    public Matrix4x4 GetProjectionMatrix(float aspect)
    {
        if (Orthographic) return Matrix4x4.Ortho(OrthographicSize, aspect, NearClipPlane, FarClipPlane);
        return Matrix4x4.Perspective(FieldOfView * Mathf.Deg2Rad, aspect, NearClipPlane, FarClipPlane);
    }
    public Matrix4x4 GetViewProjection(float aspect) => GetProjectionMatrix(aspect) * ViewMatrix;
}

public sealed class Light : Component
{
    public LightType Type { get; set; } = LightType.Directional;
    public Color Color { get; set; } = Color.white;
    public float Intensity { get; set; } = 1f;
    public float Range { get; set; } = 12f;
    public float SpotAngle { get; set; } = 45f;
    public float InnerSpotAngle { get; set; } = 22f;
    public bool CastShadows { get; set; } = true;
    public float ShadowBias { get; set; } = 0.0015f;
    public float ShadowNormalBias { get; set; } = 0.6f;
    public float ShadowStrength { get; set; } = 1f;
    public float ShadowNearPlane { get; set; } = 0.2f;
}

public sealed class MeshFilter : Component
{
    public string MeshGuid { get; set; } = "";
}

public sealed class MeshRenderer : Component
{
    public string MaterialGuid { get; set; } = "";
    public bool CastShadows { get; set; } = true;
    public bool ReceiveShadows { get; set; } = true;
    public Color Tint { get; set; } = Color.white;
    public bool Static { get; set; }
}

/// <summary>One level of detail of an <see cref="LODGroup"/>: mesh used while the projected screen height is at least
/// <see cref="ScreenRelativeTransitionHeight"/> (fraction of viewport height, 0..1).</summary>
public sealed class LodLevel
{
    public string MeshGuid { get; set; } = "";
    public float ScreenRelativeTransitionHeight { get; set; } = 0.5f;
}

/// <summary>Projected decal: the object's Transform defines a box volume (local [-0.5, 0.5]^3); the texture is projected along
/// local Z onto opaque surfaces inside the box (world position reconstructed from the scene depth buffer).</summary>
public sealed class DecalRenderer : Component
{
    /// <summary>Albedo / RGBA texture asset GUID (alpha = decal coverage).</summary>
    public string AlbedoMap { get; set; } = "";
    public Color Color { get; set; } = Color.white;
    public float Opacity { get; set; } = 1f;
    /// <summary>Edge fade width in local box units (0..0.5).</summary>
    public float EdgeFade { get; set; } = 0.12f;
}

/// <summary>Analytic GPU particle emitter: every particle derives its birth time, random ballistic motion and billboard
/// entirely in the vertex shader from the emitter's Transform position and these parameters (looping duration).</summary>
public sealed class ParticleSystem : Component
{
    public string TextureGuid { get; set; } = "";
    public int MaxParticles { get; set; } = 96;
    public float Duration { get; set; } = 2.2f;
    public float EmissionRate { get; set; } = 42f;
    public float Lifetime { get; set; } = 1.4f;
    public float Speed { get; set; } = 2.4f;
    public float Spread { get; set; } = 0.55f;
    public float StartSize { get; set; } = 0.11f;
    public float EndSize { get; set; } = 0.015f;
    public Vector3 Gravity { get; set; } = new Vector3(0f, -1.6f, 0f);
    public Color StartColor { get; set; } = new Color(1f, 0.72f, 0.32f, 1f);
    public Color EndColor { get; set; } = new Color(0.45f, 0.18f, 0.75f, 0f);
    public bool Additive { get; set; } = true;
}

/// <summary>Automatic LOD switching: picks the first level whose screen-relative threshold is met by the object's projected
/// bounding-sphere height (radius * proj[1][1] / viewDepth). Levels are ordered from highest detail (largest threshold) to lowest.</summary>
public sealed class LODGroup : Component
{
    public List<LodLevel> Levels { get; set; } = new();
    /// <summary>Optional material override for every LOD mesh (empty = the sibling MeshRenderer.MaterialGuid).</summary>
    public string MaterialGuid { get; set; } = "";
    /// <summary>Last projected screen-relative height computed by the renderer (runtime diagnostics, not serialized).</summary>
    public float CurrentScreenHeight { get; set; }
    /// <summary>Last LOD level index selected by the renderer (runtime diagnostics, not serialized).</summary>
    public int CurrentLod { get; set; } = -1;
    /// <summary>Number of times the selected LOD changed (runtime diagnostics).</summary>
    public int SwitchCount { get; set; }

    public int SelectLod(float screenRelativeHeight)
    {
        if (Levels == null || Levels.Count == 0) return -1;
        for (int i = 0; i < Levels.Count; i++)
            if (screenRelativeHeight >= Levels[i].ScreenRelativeTransitionHeight) return i;
        return Levels.Count - 1;
    }

    /// <summary>Records a renderer-selected LOD (updates diagnostics / switch counter).</summary>
    public void ApplySelection(int lod, float screenRelativeHeight)
    {
        CurrentScreenHeight = screenRelativeHeight;
        if (lod != CurrentLod) { CurrentLod = lod; SwitchCount++; }
    }
}

/// <summary>Renders an imported skinned model (glTF): multi-material sub-meshes deformed by the skeleton hierarchy under the "Skeleton" child.</summary>
public sealed class SkinnedMeshRenderer : Component
{
    /// <summary>Model asset (.glb/.gltf) that provides the skinned mesh, skeleton bind pose and embedded materials.</summary>
    public string ModelGuid { get; set; } = "";
    /// <summary>Optional material override per sub-mesh (GUID); an empty entry uses the material embedded in the model.</summary>
    public string[] MaterialGuids { get; set; } = Array.Empty<string>();
    public bool CastShadows { get; set; } = true;
    public bool ReceiveShadows { get; set; } = true;
    public Color Tint { get; set; } = Color.white;
    /// <summary>Morph target (blend shape) weights for the model's Mesh morph targets, applied on the GPU before skinning.
    /// Animated by clip MorphTracks at runtime or edited manually in the Inspector.</summary>
    public float[] MorphWeights { get; set; } = Array.Empty<float>();
}

public sealed class Animator : Component
{
    /// <summary>Animator Controller asset GUID (.controller). When set, playback is driven by the state machine instead of ClipGuid.</summary>
    public string ControllerGuid { get; set; } = "";
    /// <summary>Single-clip playback asset GUID (legacy / simple clips; ignored while a Controller is assigned).</summary>
    public string ClipGuid { get; set; } = "";
    public float Speed { get; set; } = 1f;
    public bool Loop { get; set; } = true;
    public bool PlayOnAwake { get; set; } = true;
    /// <summary>Extracts motion from the skeleton root joint and applies it to this GameObject's Transform (skeletal clips / controller).</summary>
    public bool ApplyRootMotion { get; set; } = false;
}

/// <summary>
/// Two-bone IK constraint applied by the Animator after clip sampling / controller blending. Joint paths are relative to
/// the model root's "Skeleton" child (e.g. "RootNode/RobotArmature/Bone/Body/UpperLeg.L"). TargetPath / PolePath name
/// Transforms in the scene (world position converted into the skeleton model space); when a path is empty the
/// model-space TargetPosition / PolePosition (+ Offset) is used instead.
/// </summary>
public sealed class TwoBoneIKConstraint : Component
{
    public string RootJoint { get; set; } = "";
    public string MidJoint { get; set; } = "";
    public string TipJoint { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public Vector3 TargetOffset { get; set; } = Vector3.zero;
    /// <summary>Model-space target used when TargetPath is empty.</summary>
    public Vector3 TargetPosition { get; set; } = Vector3.zero;
    public bool UsePole { get; set; } = true;
    public string PolePath { get; set; } = "";
    public Vector3 PoleOffset { get; set; } = Vector3.zero;
    /// <summary>Model-space pole point (where the elbow / knee should bend toward) used when PolePath is empty.</summary>
    public Vector3 PolePosition { get; set; } = new Vector3(0f, 0.5f, 1f);
    public float Weight { get; set; } = 1f;
}

/// <summary>
/// Aim / look-at IK constraint applied by the Animator after sampling / blending. Rotates one joint so its local
/// ForwardAxis points at the target; optional pole keeps the local UpAxis aligned (roll control).
/// Paths follow the same rules as <see cref="TwoBoneIKConstraint"/>.
/// </summary>
public sealed class LookAtIKConstraint : Component
{
    public string Joint { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public Vector3 TargetOffset { get; set; } = Vector3.zero;
    /// <summary>Model-space target used when TargetPath is empty.</summary>
    public Vector3 TargetPosition { get; set; } = new Vector3(0f, 1.5f, 2f);
    public Vector3 ForwardAxis { get; set; } = Vector3.forward;
    public Vector3 UpAxis { get; set; } = Vector3.up;
    public bool UsePole { get; set; } = false;
    public string PolePath { get; set; } = "";
    public Vector3 PoleOffset { get; set; } = Vector3.zero;
    public Vector3 PolePosition { get; set; } = new Vector3(0f, 2f, 1f);
    public float Weight { get; set; } = 1f;
    public float MaxAngleDegrees { get; set; } = 0f;
}

/// <summary>
/// Automatic foot grounding applied by the Animator after sampling / blending / IK constraints. For each configured foot
/// joint a ray is cast downward (from the animated foot position lifted by <see cref="RayUp"/>) against active scene
/// colliders via <see cref="SceneRaycast"/>; when the ground lies within <see cref="SnapDistance"/> of the animated foot
/// (or the foot penetrates it), the foot is driven to the hit point with the analytic two-bone IK chain
/// (parent(parent(foot)) - parent(foot) - foot, keeping the current knee bend as pole). Feet higher than SnapDistance
/// above the ground (e.g. mid-swing) are left untouched.
/// </summary>
public sealed class FootGrounderConstraint : Component
{
    /// <summary>Foot joint paths relative to the Skeleton root (e.g. "RootNode/.../UpperLeg.L/LowerLeg.L/Foot.L").</summary>
    public string LeftFootJoint { get; set; } = "";
    public string RightFootJoint { get; set; } = "";
    /// <summary>Clearance added above the ground hit point (world units).</summary>
    public float FootOffset { get; set; } = 0.0f;
    /// <summary>Maximum vertical distance the foot may be pulled down (or pushed up) to the ground.</summary>
    public float SnapDistance { get; set; } = 0.35f;
    /// <summary>Ray origin height above the animated foot.</summary>
    public float RayUp { get; set; } = 0.6f;
    /// <summary>Maximum downward ray length from the lifted origin.</summary>
    public float RayLength { get; set; } = 1.5f;
    public float Weight { get; set; } = 1f;
    /// <summary>Layer bitmask of colliders considered by the ground ray (default: layer 0).</summary>
    public int LayerMask { get; set; } = 1;
    /// <summary>Optional pelvis / hip joint path: lowered (up to MaxPelvisDrop) when a grounded leg cannot reach its target.</summary>
    public string HipJoint { get; set; } = "";
    public float MaxPelvisDrop { get; set; } = 0.25f;
    /// <summary>Blends the foot joint's UpAxis toward the ground hit normal (0 = keep animated foot rotation).</summary>
    public float FootRotationWeight { get; set; } = 0f;
    /// <summary>Foot joint local axis that should align with the ground normal when FootRotationWeight &gt; 0.</summary>
    public Vector3 FootUpAxis { get; set; } = Vector3.up;
    /// <summary>World up direction used for the ground ray / correction (default +Y).</summary>
    public Vector3 WorldUp { get; set; } = Vector3.up;
}

/// <summary>
/// Arbitrary-length FABRIK IK constraint applied after sampling / blending. The chain is derived from RootJoint down to
/// TipJoint by walking child links (RootJoint must be an ancestor of TipJoint). TargetPath names a scene Transform; when
/// empty the model-space TargetPosition (+Offset) is used.
/// </summary>
public sealed class MultiBoneIKConstraint : Component
{
    public string RootJoint { get; set; } = "";
    public string TipJoint { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public Vector3 TargetOffset { get; set; } = Vector3.zero;
    /// <summary>Model-space target used when TargetPath is empty.</summary>
    public Vector3 TargetPosition { get; set; } = Vector3.zero;
    public int Iterations { get; set; } = 12;
    public float Tolerance { get; set; } = 0.002f;
    public float Weight { get; set; } = 1f;
}

/// <summary>
/// Procedural secondary motion (spring bones / hair / tail / cloth-like chains). The last <see cref="BoneCount"/>
/// joints on the parent chain ending at <see cref="TipJoint"/> are simulated as a world-space Verlet spring chain
/// (gravity along <see cref="GravityDirection"/> scaled by <see cref="Gravity"/>, damping, spring pull toward the
/// animated pose, length constraints) and blended back into the pose as rotational swing. State is kept on the
/// component instance (not serialized); set Weight to 0 to reset/resnap the chain.
/// </summary>
public sealed class SpringBoneConstraint : Component
{
    public string TipJoint { get; set; } = "";
    public int BoneCount { get; set; } = 3;
    /// <summary>Per-step pull toward the animated target position (0..1).</summary>
    public float Stiffness { get; set; } = 0.25f;
    /// <summary>Velocity retention per step (0..1, higher = swings longer).</summary>
    public float Damping { get; set; } = 0.9f;
    /// <summary>Gravity multiplier (world gravity 9.81 m/s² along GravityDirection).</summary>
    public float Gravity { get; set; } = 0f;
    public Vector3 GravityDirection { get; set; } = new Vector3(0f, -1f, 0f);
    public float Weight { get; set; } = 1f;

    // runtime simulation state (not serialized)
    public Vector3[] _pos, _prev;
    public bool _valid;
}

/// <summary>
/// Procedural physics ragdoll: particles at every joint of the subtree under <see cref="RootJoint"/> (empty = skeleton
/// root) are simulated in world space with gravity, Verlet integration, bone-length distance constraints and collider
/// ground collisions, then blended over the animated pose by <see cref="Blend"/> (0 = animation, 1 = full ragdoll;
/// animate this value from gameplay). Rotations are reconstructed by aligning each joint toward its primary child's
/// simulated position; the subtree root's translation is also blended and written. State lives on the component.
/// </summary>
public sealed class RagdollConstraint : Component
{
    public string RootJoint { get; set; } = "";
    public float Blend { get; set; } = 0f;
    public Vector3 Gravity { get; set; } = new Vector3(0f, -9.81f, 0f);
    public float Damping { get; set; } = 0.98f;
    public int Iterations { get; set; } = 4;
    public bool CollideGround { get; set; } = true;
    public float CollisionRadius { get; set; } = 0.15f;
    public float RayUp { get; set; } = 1f;
    public float RayLength { get; set; } = 5f;
    public int LayerMask { get; set; } = 1;

    // runtime simulation state (not serialized)
    public int[] _joints;
    public int[] _parentIdx;
    public Vector3[] _pos, _prev;
    public float[] _lengths;
    public bool _valid;
}

public sealed class Rigidbody : Component
{
    public float Mass { get; set; } = 1f;
    public float Drag { get; set; } = 0f;
    public float AngularDrag { get; set; } = 0.05f;
    public bool UseGravity { get; set; } = true;
    public bool IsKinematic { get; set; } = false;
    public bool FreezeRotation { get; set; } = false;
    public bool FreezePosition { get; set; } = false;
}

public abstract class Collider : Component
{
    public Vector3 Center { get; set; } = Vector3.zero;
    public bool IsTrigger { get; set; } = false;
}

public sealed class BoxCollider : Collider
{
    public Vector3 Size { get; set; } = Vector3.one;
}

public sealed class SphereCollider : Collider
{
    public float Radius { get; set; } = 0.5f;
}

public sealed class CapsuleCollider : Collider
{
    public float Radius { get; set; } = 0.5f;
    public float Height { get; set; } = 2f;
}

public sealed class MeshCollider : Collider
{
    public string MeshGuid { get; set; } = "";
    public bool Convex { get; set; } = false;
}
