using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orion;

/// <summary>Custom serialization for components (Unity-style YAML replacement: readable JSON).</summary>
public static class ComponentSerializer
{
    public static void CopyFields(Component src, Component dst)
    {
        var t = src.GetType();
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0) continue;
            if (p.Name == "GameObject" || p.Name == "Transform" || p.Name == "Name" || p.Name == "Enabled") continue;
            try { p.SetValue(dst, p.GetValue(src)); } catch { }
        }
    }

    static JsonArray Vec3(Vector3 v) => new(v.x, v.y, v.z);
    static JsonArray Quat(Quaternion q) => new(q.x, q.y, q.z, q.w);
    static JsonArray Col(Color c) => new(c.r, c.g, c.b, c.a);
    static Vector3 ToVec3(JsonNode n) => n == null ? Vector3.zero : new Vector3((float)n[0], (float)n[1], (float)n[2]);
    static Quaternion ToQuat(JsonNode n) => n == null ? Quaternion.identity : new Quaternion((float)n[0], (float)n[1], (float)n[2], (float)n[3]);
    static Color ToCol(JsonNode n) => n == null ? Color.white : new Color((float)n[0], (float)n[1], (float)n[2], (float)n[3]);

    public static JsonObject Save(Component c)
    {
        var o = new JsonObject { ["type"] = c.GetType().Name };
        switch (c)
        {
            case Camera cam:
                o["fov"] = cam.FieldOfView; o["near"] = cam.NearClipPlane; o["far"] = cam.FarClipPlane;
                o["bg"] = Col(cam.Background); o["clearSkybox"] = cam.ClearSkybox; o["exposure"] = cam.Exposure;
                o["depth"] = cam.Depth; o["ortho"] = cam.Orthographic; o["orthoSize"] = cam.OrthographicSize;
                break;
            case Light l:
                o["lightType"] = (int)l.Type; o["color"] = Col(l.Color); o["intensity"] = l.Intensity; o["range"] = l.Range;
                o["spotAngle"] = l.SpotAngle; o["innerSpotAngle"] = l.InnerSpotAngle; o["castShadows"] = l.CastShadows;
                o["shadowBias"] = l.ShadowBias; o["shadowNormalBias"] = l.ShadowNormalBias; o["shadowStrength"] = l.ShadowStrength; o["shadowNear"] = l.ShadowNearPlane;
                break;
            case MeshFilter mf:
                o["meshGuid"] = mf.MeshGuid; break;
            case MeshRenderer mr:
                o["materialGuid"] = mr.MaterialGuid; o["castShadows"] = mr.CastShadows; o["receiveShadows"] = mr.ReceiveShadows; o["tint"] = Col(mr.Tint); o["static"] = mr.Static;
                break;
            case SkinnedMeshRenderer smr:
                o["modelGuid"] = smr.ModelGuid;
                {
                    var mg = new JsonArray();
                    foreach (var g in smr.MaterialGuids ?? Array.Empty<string>()) mg.Add(g ?? "");
                    o["materialGuids"] = mg;
                }
                o["castShadows"] = smr.CastShadows; o["receiveShadows"] = smr.ReceiveShadows; o["tint"] = Col(smr.Tint);
                if (smr.MorphWeights != null && smr.MorphWeights.Length > 0)
                {
                    var ma = new JsonArray();
                    foreach (var w in smr.MorphWeights) ma.Add(w);
                    o["morphWeights"] = ma;
                }
                break;
            case Animator a:
                o["controllerGuid"] = a.ControllerGuid ?? ""; o["clipGuid"] = a.ClipGuid; o["speed"] = a.Speed; o["loop"] = a.Loop; o["playOnAwake"] = a.PlayOnAwake; o["applyRootMotion"] = a.ApplyRootMotion;
                break;            case DecalRenderer dec:
                o["albedoMap"] = dec.AlbedoMap ?? ""; o["color"] = Col(dec.Color); o["opacity"] = dec.Opacity; o["edgeFade"] = dec.EdgeFade;
                break;
            case ParticleSystem ps:
                o["textureGuid"] = ps.TextureGuid ?? ""; o["maxParticles"] = ps.MaxParticles; o["duration"] = ps.Duration; o["emissionRate"] = ps.EmissionRate;
                o["lifetime"] = ps.Lifetime; o["speed"] = ps.Speed; o["spread"] = ps.Spread; o["startSize"] = ps.StartSize; o["endSize"] = ps.EndSize;
                o["gravity"] = Vec3(ps.Gravity); o["startColor"] = Col(ps.StartColor); o["endColor"] = Col(ps.EndColor); o["additive"] = ps.Additive;
                break;
            case LODGroup lod:
                {
                    var la = new JsonArray();
                    foreach (var lv in lod.Levels ?? new List<LodLevel>())
                        la.Add(new JsonObject { ["meshGuid"] = lv.MeshGuid ?? "", ["threshold"] = lv.ScreenRelativeTransitionHeight });
                    o["levels"] = la;
                    o["materialGuid"] = lod.MaterialGuid ?? "";
                }
                break;

            case TwoBoneIKConstraint ik:
                o["rootJoint"] = ik.RootJoint ?? ""; o["midJoint"] = ik.MidJoint ?? ""; o["tipJoint"] = ik.TipJoint ?? "";
                o["targetPath"] = ik.TargetPath ?? ""; o["targetPos"] = Vec3(ik.TargetPosition); o["targetOffset"] = Vec3(ik.TargetOffset);
                o["usePole"] = ik.UsePole; o["polePath"] = ik.PolePath ?? ""; o["polePos"] = Vec3(ik.PolePosition); o["poleOffset"] = Vec3(ik.PoleOffset);
                o["weight"] = ik.Weight;
                break;
            case LookAtIKConstraint la:
                o["joint"] = la.Joint ?? ""; o["targetPath"] = la.TargetPath ?? ""; o["targetPos"] = Vec3(la.TargetPosition); o["targetOffset"] = Vec3(la.TargetOffset);
                o["forwardAxis"] = Vec3(la.ForwardAxis); o["upAxis"] = Vec3(la.UpAxis); o["usePole"] = la.UsePole;
                o["polePath"] = la.PolePath ?? ""; o["polePos"] = Vec3(la.PolePosition); o["poleOffset"] = Vec3(la.PoleOffset);
                o["weight"] = la.Weight; o["maxAngle"] = la.MaxAngleDegrees;
                break;
            case FootGrounderConstraint fg:
                o["leftFoot"] = fg.LeftFootJoint ?? ""; o["rightFoot"] = fg.RightFootJoint ?? "";
                o["footOffset"] = fg.FootOffset; o["snapDistance"] = fg.SnapDistance; o["rayUp"] = fg.RayUp; o["rayLength"] = fg.RayLength;
                o["weight"] = fg.Weight; o["layerMask"] = fg.LayerMask;
                o["hipJoint"] = fg.HipJoint ?? ""; o["maxPelvisDrop"] = fg.MaxPelvisDrop; o["footRotationWeight"] = fg.FootRotationWeight;
                o["footUpAxis"] = Vec3(fg.FootUpAxis); o["worldUp"] = Vec3(fg.WorldUp);
                break;
            case MultiBoneIKConstraint mb:
                o["rootJoint"] = mb.RootJoint ?? ""; o["tipJoint"] = mb.TipJoint ?? ""; o["targetPath"] = mb.TargetPath ?? "";
                o["targetPos"] = Vec3(mb.TargetPosition); o["targetOffset"] = Vec3(mb.TargetOffset);
                o["iterations"] = mb.Iterations; o["tolerance"] = mb.Tolerance; o["weight"] = mb.Weight;
                break;
            case SpringBoneConstraint sb:
                o["tipJoint"] = sb.TipJoint ?? ""; o["boneCount"] = sb.BoneCount; o["stiffness"] = sb.Stiffness; o["damping"] = sb.Damping;
                o["gravity"] = sb.Gravity; o["gravityDir"] = Vec3(sb.GravityDirection); o["weight"] = sb.Weight;
                break;
            case RagdollConstraint rg:
                o["rootJoint"] = rg.RootJoint ?? ""; o["blend"] = rg.Blend; o["gravity"] = Vec3(rg.Gravity); o["damping"] = rg.Damping;
                o["iterations"] = rg.Iterations; o["collideGround"] = rg.CollideGround; o["collisionRadius"] = rg.CollisionRadius;
                o["rayUp"] = rg.RayUp; o["rayLength"] = rg.RayLength; o["layerMask"] = rg.LayerMask;
                break;
            case Rigidbody rb:
                o["mass"] = rb.Mass; o["drag"] = rb.Drag; o["angularDrag"] = rb.AngularDrag; o["useGravity"] = rb.UseGravity;
                o["isKinematic"] = rb.IsKinematic; o["freezeRotation"] = rb.FreezeRotation; o["freezePosition"] = rb.FreezePosition;
                break;
            case BoxCollider bc:
                o["center"] = Vec3(bc.Center); o["size"] = Vec3(bc.Size); o["isTrigger"] = bc.IsTrigger; break;
            case SphereCollider sc:
                o["center"] = Vec3(sc.Center); o["radius"] = sc.Radius; o["isTrigger"] = sc.IsTrigger; break;
            case CapsuleCollider cc:
                o["center"] = Vec3(cc.Center); o["radius"] = cc.Radius; o["height"] = cc.Height; o["isTrigger"] = cc.IsTrigger; break;
            case MeshCollider mc:
                o["meshGuid"] = mc.MeshGuid; o["convex"] = mc.Convex; o["isTrigger"] = mc.IsTrigger; break;
            case Collider col:
                o["center"] = Vec3(col.Center); o["isTrigger"] = col.IsTrigger; break;
            default:
                o["enabled"] = c.Enabled;
                break;
        }
        if (c is not Collider && c is not Transform) o["enabled"] = c.Enabled;
        return o;
    }

    public static Component Load(GameObject go, JsonObject o)
    {
        string type = (string)o["type"] ?? "";
        Component c = null;
        switch (type)
        {
            case "Camera":
                c = new Camera { FieldOfView = F(o, "fov", 60f), NearClipPlane = F(o, "near", 0.1f), FarClipPlane = F(o, "far", 600f),
                    Background = ToCol(o["bg"]), ClearSkybox = B(o, "clearSkybox", true), Exposure = F(o, "exposure", 1f), Depth = I(o, "depth", 0),
                    Orthographic = B(o, "ortho", false), OrthographicSize = F(o, "orthoSize", 5f) };
                break;
            case "Light":
                c = new Light { Type = (LightType)I(o, "lightType", 0), Color = ToCol(o["color"]), Intensity = F(o, "intensity", 1f), Range = F(o, "range", 12f),
                    SpotAngle = F(o, "spotAngle", 45f), InnerSpotAngle = F(o, "innerSpotAngle", 22f), CastShadows = B(o, "castShadows", true),
                    ShadowBias = F(o, "shadowBias", 0.0015f), ShadowNormalBias = F(o, "shadowNormalBias", 0.6f), ShadowStrength = F(o, "shadowStrength", 1f), ShadowNearPlane = F(o, "shadowNear", 0.2f) };
                break;
            case "MeshFilter": c = new MeshFilter { MeshGuid = S(o, "meshGuid") }; break;
            case "MeshRenderer":
                c = new MeshRenderer { MaterialGuid = S(o, "materialGuid"), CastShadows = B(o, "castShadows", true), ReceiveShadows = B(o, "receiveShadows", true), Tint = o["tint"] != null ? ToCol(o["tint"]) : Color.white, Static = B(o, "static", false) };
                break;
            case "SkinnedMeshRenderer":
                {
                    var smr = new SkinnedMeshRenderer { ModelGuid = S(o, "modelGuid"), CastShadows = B(o, "castShadows", true), ReceiveShadows = B(o, "receiveShadows", true), Tint = o["tint"] != null ? ToCol(o["tint"]) : Color.white };
                    if (o["materialGuids"] is JsonArray mga)
                    {
                        var arr = new string[mga.Count];
                        for (int i = 0; i < mga.Count; i++) arr[i] = mga[i] != null ? ((string)mga[i] ?? "") : "";
                        smr.MaterialGuids = arr;
                    }
                    if (o["morphWeights"] is JsonArray mwa)
                    {
                        var arr = new float[mwa.Count];
                        for (int i = 0; i < mwa.Count; i++) arr[i] = mwa[i] != null ? (float)mwa[i] : 0f;
                        smr.MorphWeights = arr;
                    }
                    c = smr;
                }
                break;
            case "Animator": c = new Animator { ControllerGuid = S(o, "controllerGuid"), ClipGuid = S(o, "clipGuid"), Speed = F(o, "speed", 1f), Loop = B(o, "loop", true), PlayOnAwake = B(o, "playOnAwake", true), ApplyRootMotion = B(o, "applyRootMotion", false) }; break;
            case "DecalRenderer":
                c = new DecalRenderer { AlbedoMap = S(o, "albedoMap"), Color = o["color"] != null ? ToCol(o["color"]) : Color.white, Opacity = F(o, "opacity", 1f), EdgeFade = F(o, "edgeFade", 0.12f) };
                break;
            case "ParticleSystem":
                c = new ParticleSystem
                {
                    TextureGuid = S(o, "textureGuid"), MaxParticles = I(o, "maxParticles", 96), Duration = F(o, "duration", 2.2f), EmissionRate = F(o, "emissionRate", 42f),
                    Lifetime = F(o, "lifetime", 1.4f), Speed = F(o, "speed", 2.4f), Spread = F(o, "spread", 0.55f), StartSize = F(o, "startSize", 0.11f), EndSize = F(o, "endSize", 0.015f),
                    Gravity = o["gravity"] != null ? ToVec3(o["gravity"]) : new Vector3(0f, -1.6f, 0f),
                    StartColor = o["startColor"] != null ? ToCol(o["startColor"]) : new Color(1f, 0.72f, 0.32f, 1f),
                    EndColor = o["endColor"] != null ? ToCol(o["endColor"]) : new Color(0.45f, 0.18f, 0.75f, 0f),
                    Additive = B(o, "additive", true)
                };
                break;
            case "LODGroup":
                {
                    var lod = new LODGroup { MaterialGuid = S(o, "materialGuid") };
                    if (o["levels"] is JsonArray lva)
                        foreach (var ln in lva)
                            if (ln is JsonObject lo)
                                lod.Levels.Add(new LodLevel { MeshGuid = S(lo, "meshGuid"), ScreenRelativeTransitionHeight = F(lo, "threshold", 0.5f) });
                    c = lod;
                }
                break;
            case "TwoBoneIKConstraint":
                c = new TwoBoneIKConstraint { RootJoint = S(o, "rootJoint"), MidJoint = S(o, "midJoint"), TipJoint = S(o, "tipJoint"),
                    TargetPath = S(o, "targetPath"), TargetPosition = ToVec3(o["targetPos"]), TargetOffset = ToVec3(o["targetOffset"]),
                    UsePole = B(o, "usePole", true), PolePath = S(o, "polePath"), PolePosition = o["polePos"] != null ? ToVec3(o["polePos"]) : new Vector3(0f, 0.5f, 1f), PoleOffset = ToVec3(o["poleOffset"]),
                    Weight = F(o, "weight", 1f) };
                break;
            case "LookAtIKConstraint":
                c = new LookAtIKConstraint { Joint = S(o, "joint"), TargetPath = S(o, "targetPath"), TargetPosition = o["targetPos"] != null ? ToVec3(o["targetPos"]) : new Vector3(0f, 1.5f, 2f), TargetOffset = ToVec3(o["targetOffset"]),
                    ForwardAxis = o["forwardAxis"] != null ? ToVec3(o["forwardAxis"]) : Vector3.forward, UpAxis = o["upAxis"] != null ? ToVec3(o["upAxis"]) : Vector3.up,
                    UsePole = B(o, "usePole", false), PolePath = S(o, "polePath"), PolePosition = o["polePos"] != null ? ToVec3(o["polePos"]) : new Vector3(0f, 2f, 1f), PoleOffset = ToVec3(o["poleOffset"]),
                    Weight = F(o, "weight", 1f), MaxAngleDegrees = F(o, "maxAngle", 0f) };
                break;
            case "FootGrounderConstraint":
                c = new FootGrounderConstraint { LeftFootJoint = S(o, "leftFoot"), RightFootJoint = S(o, "rightFoot"),
                    FootOffset = F(o, "footOffset", 0f), SnapDistance = F(o, "snapDistance", 0.35f), RayUp = F(o, "rayUp", 0.6f), RayLength = F(o, "rayLength", 1.5f),
                    Weight = F(o, "weight", 1f), LayerMask = I(o, "layerMask", 1), HipJoint = S(o, "hipJoint"), MaxPelvisDrop = F(o, "maxPelvisDrop", 0.25f),
                    FootRotationWeight = F(o, "footRotationWeight", 0f),
                    FootUpAxis = o["footUpAxis"] != null ? ToVec3(o["footUpAxis"]) : Vector3.up,
                    WorldUp = o["worldUp"] != null ? ToVec3(o["worldUp"]) : Vector3.up };
                break;
            case "MultiBoneIKConstraint":
                c = new MultiBoneIKConstraint { RootJoint = S(o, "rootJoint"), TipJoint = S(o, "tipJoint"), TargetPath = S(o, "targetPath"),
                    TargetPosition = ToVec3(o["targetPos"]), TargetOffset = ToVec3(o["targetOffset"]),
                    Iterations = I(o, "iterations", 12), Tolerance = F(o, "tolerance", 0.002f), Weight = F(o, "weight", 1f) };
                break;
            case "SpringBoneConstraint":
                c = new SpringBoneConstraint { TipJoint = S(o, "tipJoint"), BoneCount = I(o, "boneCount", 3), Stiffness = F(o, "stiffness", 0.25f),
                    Damping = F(o, "damping", 0.9f), Gravity = F(o, "gravity", 0f),
                    GravityDirection = o["gravityDir"] != null ? ToVec3(o["gravityDir"]) : new Vector3(0f, -1f, 0f), Weight = F(o, "weight", 1f) };
                break;
            case "RagdollConstraint":
                c = new RagdollConstraint { RootJoint = S(o, "rootJoint"), Blend = F(o, "blend", 0f), Gravity = o["gravity"] != null ? ToVec3(o["gravity"]) : new Vector3(0f, -9.81f, 0f),
                    Damping = F(o, "damping", 0.98f), Iterations = I(o, "iterations", 4), CollideGround = B(o, "collideGround", true),
                    CollisionRadius = F(o, "collisionRadius", 0.15f), RayUp = F(o, "rayUp", 1f), RayLength = F(o, "rayLength", 5f), LayerMask = I(o, "layerMask", 1) };
                break;
            case "Rigidbody":
                c = new Rigidbody { Mass = F(o, "mass", 1f), Drag = F(o, "drag", 0f), AngularDrag = F(o, "angularDrag", 0.05f), UseGravity = B(o, "useGravity", true), IsKinematic = B(o, "isKinematic", false), FreezeRotation = B(o, "freezeRotation", false), FreezePosition = B(o, "freezePosition", false) };
                break;
            case "BoxCollider": c = new BoxCollider { Center = ToVec3(o["center"]), Size = ToVec3(o["size"] ?? Vec3(Vector3.one)), IsTrigger = B(o, "isTrigger", false) }; break;
            case "SphereCollider": c = new SphereCollider { Center = ToVec3(o["center"]), Radius = F(o, "radius", 0.5f), IsTrigger = B(o, "isTrigger", false) }; break;
            case "CapsuleCollider": c = new CapsuleCollider { Center = ToVec3(o["center"]), Radius = F(o, "radius", 0.5f), Height = F(o, "height", 2f), IsTrigger = B(o, "isTrigger", false) }; break;
            case "MeshCollider": c = new MeshCollider { MeshGuid = S(o, "meshGuid"), Convex = B(o, "convex", false), IsTrigger = B(o, "isTrigger", false) }; break;
        }
        if (c == null) return null;
        c.Name = go.Name;
        c.Enabled = B(o, "enabled", true);
        go.AddComponentRaw(c);
        return c;
    }

    static float F(JsonObject o, string k, float def) => o[k] != null ? (float)o[k] : def;
    static int I(JsonObject o, string k, int def) => o[k] != null ? (int)o[k] : def;
    static bool B(JsonObject o, string k, bool def) => o[k] != null ? (bool)o[k] : def;
    static string S(JsonObject o, string k) => o[k] != null ? (string)o[k] : "";
}

public static class SceneSerializer
{
    public static JsonObject SaveGameObject(GameObject go)
    {
        var o = new JsonObject
        {
            ["name"] = go.Name, ["active"] = go.ActiveSelf, ["tag"] = go.Tag, ["layer"] = go.Layer,
            ["position"] = new JsonArray(go.Transform.LocalPosition.x, go.Transform.LocalPosition.y, go.Transform.LocalPosition.z),
            ["rotation"] = new JsonArray(go.Transform.LocalRotation.x, go.Transform.LocalRotation.y, go.Transform.LocalRotation.z, go.Transform.LocalRotation.w),
            ["scale"] = new JsonArray(go.Transform.LocalScale.x, go.Transform.LocalScale.y, go.Transform.LocalScale.z),
        };
        var comps = new JsonArray();
        foreach (var c in go.Components) { if (c is Transform) continue; comps.Add(ComponentSerializer.Save(c)); }
        o["components"] = comps;
        var children = new JsonArray();
        foreach (var ch in go.Transform.Children) children.Add(SaveGameObject(ch.GameObject));
        o["children"] = children;
        return o;
    }

    public static GameObject LoadGameObject(JsonObject o)
    {
        var go = new GameObject((string)o["name"] ?? "GameObject");
        go.ActiveSelf = o["active"] != null ? (bool)o["active"] : true;
        go.Tag = (string)o["tag"] ?? "Untagged";
        go.Layer = o["layer"] != null ? (int)o["layer"] : 0;
        var p = o["position"]; var r = o["rotation"]; var s = o["scale"];
        if (p != null) go.Transform.LocalPosition = new Vector3((float)p[0], (float)p[1], (float)p[2]);
        if (r != null) go.Transform.LocalRotation = new Quaternion((float)r[0], (float)r[1], (float)r[2], (float)r[3]);
        if (s != null) go.Transform.LocalScale = new Vector3((float)s[0], (float)s[1], (float)s[2]);
        if (o["components"] is JsonArray comps)
            foreach (var cn in comps) if (cn is JsonObject co) ComponentSerializer.Load(go, co);
        if (o["children"] is JsonArray children)
            foreach (var ch in children) if (ch is JsonObject cho)
            {
                var child = LoadGameObject(cho);
                child.Transform.SetParent(go.Transform, false);
            }
        return go;
    }

    public static string Save(Scene scene)
    {
        var root = new JsonObject
        {
            ["name"] = scene.Name,
            ["version"] = 1,
        };
        var l = scene.Lighting;
        if (l != null && !l.IsDefault)
        {
            root["lighting"] = new JsonObject
            {
                ["environment"] = l.EnvironmentGuid ?? "",
                ["environmentIntensity"] = l.EnvironmentIntensity,
                ["environmentRotation"] = l.EnvironmentRotation,
                ["heightFogDensity"] = l.HeightFogDensity,
                ["heightFogBaseHeight"] = l.HeightFogBaseHeight,
                ["heightFogFalloff"] = l.HeightFogFalloff,
                ["tonemap"] = l.TonemapMode,
                ["taa"] = l.Taa,
                ["autoExposure"] = l.AutoExposure,
                ["ssr"] = l.Ssr,
                ["ssrIntensity"] = l.SsrIntensity,
                ["ssrMaxDistance"] = l.SsrMaxDistance,
                ["lutGuid"] = l.LutGuid ?? "",
                ["postGraphGuid"] = l.PostGraphGuid ?? "", ["skyGraphGuid"] = l.SkyGraphGuid ?? "",
                ["view"] = l.HasViewHint ? new JsonObject { ["target"] = new JsonArray(l.ViewTarget.x, l.ViewTarget.y, l.ViewTarget.z), ["yaw"] = l.ViewYaw, ["pitch"] = l.ViewPitch, ["dist"] = l.ViewDist } : null,
                ["lutIntensity"] = l.LutIntensity,
            };
        }
        var roots = new JsonArray();
        foreach (var go in scene.Roots) roots.Add(SaveGameObject(go));
        root["roots"] = roots;
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static Scene Load(string json, string filePath = null)
    {
        var root = JsonNode.Parse(json) as JsonObject;
        var scene = new Scene { Name = (string)root["name"] ?? "Untitled", FilePath = filePath };
        if (root["lighting"] is JsonObject lo)
        {
            var l = scene.Lighting;
            l.EnvironmentGuid = (string)lo["environment"] ?? "";
            if (lo["environmentIntensity"] != null) l.EnvironmentIntensity = (float)lo["environmentIntensity"];
            if (lo["environmentRotation"] != null) l.EnvironmentRotation = (float)lo["environmentRotation"];
            if (lo["heightFogDensity"] != null) l.HeightFogDensity = (float)lo["heightFogDensity"];
            if (lo["heightFogBaseHeight"] != null) l.HeightFogBaseHeight = (float)lo["heightFogBaseHeight"];
            if (lo["heightFogFalloff"] != null) l.HeightFogFalloff = (float)lo["heightFogFalloff"];
            if (lo["tonemap"] != null) l.TonemapMode = (int)lo["tonemap"];
            if (lo["taa"] != null) l.Taa = (bool)lo["taa"];
            if (lo["autoExposure"] != null) l.AutoExposure = (bool)lo["autoExposure"];
            if (lo["ssr"] != null) l.Ssr = (bool)lo["ssr"];
            if (lo["ssrIntensity"] != null) l.SsrIntensity = (float)lo["ssrIntensity"];
            if (lo["ssrMaxDistance"] != null) l.SsrMaxDistance = (float)lo["ssrMaxDistance"];
            l.LutGuid = (string)lo["lutGuid"] ?? "";
            l.PostGraphGuid = (string)lo["postGraphGuid"] ?? "";
            l.SkyGraphGuid = (string)lo["skyGraphGuid"] ?? "";
            if (lo["view"] is JsonObject vo) { l.HasViewHint = true; l.ViewTarget = vo["target"] is JsonArray ta && ta.Count >= 3 ? new Vector3((float)ta[0], (float)ta[1], (float)ta[2]) : l.ViewTarget; l.ViewYaw = vo["yaw"] != null ? (float)vo["yaw"] : l.ViewYaw; l.ViewPitch = vo["pitch"] != null ? (float)vo["pitch"] : l.ViewPitch; l.ViewDist = vo["dist"] != null ? (float)vo["dist"] : l.ViewDist; }
            if (lo["lutIntensity"] != null) l.LutIntensity = (float)lo["lutIntensity"];
        }
        scene.SuppressChanged = true;
        if (root["roots"] is JsonArray roots)
            foreach (var rn in roots) if (rn is JsonObject ro)
            {
                var go = LoadGameObject(ro);
                scene.RegisterRoot(go);
            }
        scene.SuppressChanged = false;
        return scene;
    }

    public static Scene Clone(Scene src) => Load(Save(src));
}
