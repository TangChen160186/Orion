using Orion.Assets;
using Orion.Rendering;
using Orion.UI;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    // ================================================================== render reference scenes + golden screenshot regression
    // --render-golden : renders every scenario at 1280x720 and (re)writes Screenshots/render/<name>.png
    // --render-test   : renders every scenario, reads the final LDR image back from the GPU and compares it with the golden PNG
    const int RtWidth = 1280, RtHeight = 720;
    string[] LastPassNames = Array.Empty<string>();
    RenderResult LastResult;
    Scene LastSceneForVerify;
    string RenderGoldenDir => Path.Combine(ProjectRoot, "Screenshots", "render");

    // ---- scene building helpers (also used by --demo-ui 27 to show the reference scene in the editor)
    static GameObject RtAddFloor(Scene scene, Vector3 pos, Vector3 scale)
    {
        var go = scene.CreateGameObject("Studio Floor");
        go.Transform.LocalPosition = pos;
        go.Transform.LocalScale = scale;
        go.AddComponent(new MeshFilter { MeshGuid = AssetDatabase.GetGuid("Assets/Models/Plane.obj") });
        go.AddComponent(new MeshRenderer { MaterialGuid = AssetDatabase.GetGuid("Assets/Materials/Studio Floor.mat"), CastShadows = false });
        return go;
    }

    static GameObject RtAddDirectional(Scene scene, string name, Vector3 forward, Color color, float intensity, bool castShadows)
    {
        var go = scene.CreateGameObject(name);
        go.Transform.LocalRotation = Quaternion.LookRotation(forward.normalized, Vector3.up);
        go.AddComponent(new Light { Type = LightType.Directional, Color = color, Intensity = intensity, CastShadows = castShadows, ShadowStrength = 0.95f });
        return go;
    }

    static GameObject RtAddPoint(Scene scene, string name, Vector3 pos, Color color, float intensity, float range)
    {
        var go = scene.CreateGameObject(name);
        go.Transform.LocalPosition = pos;
        go.AddComponent(new Light { Type = LightType.Point, Color = color, Intensity = intensity, Range = range, CastShadows = false });
        return go;
    }

    static Camera RtAddCamera(Scene scene, Vector3 pos, Vector3 target, float fov = 38f)
    {
        var go = scene.CreateGameObject("Render Camera");
        go.Transform.LocalPosition = pos;
        go.Transform.LocalRotation = Quaternion.LookRotation((target - pos).normalized, Vector3.up);
        return (Camera)go.AddComponent(new Camera { FieldOfView = fov, NearClipPlane = 0.1f, FarClipPlane = 80f, ClearSkybox = true, Exposure = 1.0f });
    }

    static GameObject RtAddMesh(Scene scene, string name, string meshPath, string materialPath, Vector3 pos, Vector3 euler, Vector3 scale, bool castShadows = true)
    {
        var go = scene.CreateGameObject(name);
        go.Transform.LocalPosition = pos;
        go.Transform.LocalRotation = euler.sqrMagnitude > 0f ? Quaternion.Euler(euler.x, euler.y, euler.z) : Quaternion.identity;
        go.Transform.LocalScale = scale;
        go.AddComponent(new MeshFilter { MeshGuid = AssetDatabase.GetGuid(meshPath) });
        go.AddComponent(new MeshRenderer { MaterialGuid = AssetDatabase.GetGuid(materialPath), CastShadows = castShadows });
        return go;
    }

    static RenderSettings RtSettings() => new()
    {
        ShowGrid = false, Shadows = true, Ssao = true, Bloom = true,
        ShadowResolution = 2048, ShadowDistance = 30f, CascadeCount = 4, ShadowStrength = 0.92f,
        AmbientStrength = 0.36f, FogDensity = 0f, SsaoRadius = 0.55f, SsaoIntensity = 1.05f, SsaoBias = 0.025f,
        BloomThreshold = 1.05f, BloomKnee = 0.55f, BloomIntensity = 0.6f,
        Exposure = 1.0f, Contrast = 1.04f, Saturation = 1.06f, Vignette = 0.28f, Temperature = 0f, Fxaa = true
    };

    /// <summary>PBR showcase: multi-material glTF (textured sphere, copper cube, emissive blend panel) + GLB torus knot on a studio floor.</summary>
    static Scene BuildPbrShowcase(out Camera cam)
    {
        var scene = new Scene { Name = "PBRShowcase" };
        scene.SuppressChanged = true;
        RtAddFloor(scene, new Vector3(0f, 0f, 1.2f), new Vector3(20f, 1f, 20f));
        string pbrGuid = AssetDatabase.GetGuid("Assets/Models/OrionPBR/OrionPBR.gltf");
        string orbGuid = AssetDatabase.GetGuid("Assets/Models/OrionOrb/OrionOrb.glb");
        if (!string.IsNullOrEmpty(pbrGuid)) ModelInstance.Instantiate(scene, pbrGuid, null, new Vector3(0f, 0.02f, 0.4f), Quaternion.identity, 1f, "OrionPBR");
        if (!string.IsNullOrEmpty(orbGuid)) ModelInstance.Instantiate(scene, orbGuid, null, new Vector3(2.42f, 1.62f, 2.85f), Quaternion.Euler(0f, 35f, 0f), 1.0f, "OrionOrb");
        RtAddDirectional(scene, "Studio Key", new Vector3(0.48f, -0.74f, 0.47f), new Color(1.0f, 0.95f, 0.86f), 3.1f, true);
        RtAddDirectional(scene, "Studio Fill", new Vector3(-0.62f, -0.28f, 0.73f), new Color(0.55f, 0.68f, 1.0f), 0.55f, false);
        RtAddDirectional(scene, "Studio Rim", new Vector3(-0.22f, -0.3f, -0.93f), new Color(0.45f, 0.72f, 1.0f), 0.85f, false);
        RtAddPoint(scene, "Warm Accent", new Vector3(-2.7f, 1.25f, -1.1f), new Color(1.0f, 0.6f, 0.3f), 8.0f, 7.5f);
        RtAddPoint(scene, "Cyan Accent", new Vector3(2.9f, 1.2f, -0.7f), new Color(0.3f, 0.68f, 1.0f), 7.0f, 7.5f);
        cam = RtAddCamera(scene, new Vector3(0.0f, 1.78f, -6.2f), new Vector3(0.05f, 1.1f, 0.45f), 38f);
        scene.SuppressChanged = false;
        return scene;
    }

    /// <summary>Close-up of the GLB torus knot: embedded PNG texture set (albedo/normal/ORM/emissive) with normal-map + emissive detail.</summary>
    static Scene BuildOrbCloseup(out Camera cam)
    {
        var scene = new Scene { Name = "OrbCloseup" };
        scene.SuppressChanged = true;
        RtAddFloor(scene, new Vector3(0f, 0f, 0.2f), new Vector3(16f, 1f, 16f));
        string orbGuid = AssetDatabase.GetGuid("Assets/Models/OrionOrb/OrionOrb.glb");
        if (!string.IsNullOrEmpty(orbGuid)) ModelInstance.Instantiate(scene, orbGuid, null, new Vector3(0f, 1.45f, 0.2f), Quaternion.Euler(0f, 25f, 0f), 1.25f, "OrionOrb");
        RtAddDirectional(scene, "Key", new Vector3(0.42f, -0.66f, 0.62f), new Color(1.0f, 0.95f, 0.88f), 3.2f, true);
        RtAddDirectional(scene, "Fill", new Vector3(-0.7f, -0.2f, 0.68f), new Color(0.5f, 0.66f, 1.0f), 0.6f, false);
        RtAddDirectional(scene, "Rim", new Vector3(-0.35f, -0.25f, -0.9f), new Color(1.0f, 0.55f, 0.3f), 0.9f, false);
        RtAddPoint(scene, "Cyan Accent", new Vector3(1.6f, 1.0f, -1.8f), new Color(0.28f, 0.7f, 1.0f), 5f, 6f);
        cam = RtAddCamera(scene, new Vector3(0.0f, 1.5f, -5.0f), new Vector3(0.0f, 1.45f, 0.2f), 36f);
        scene.SuppressChanged = false;
        return scene;
    }

    /// <summary>R2 Shader Graph showcase: Light stage (banded toon diffuse), unshaded additive hologram, vertex-displaced cutout
    /// sphere with striped shadows, and a cull_front unshaded "inside out" object.</summary>
    static Scene BuildGraphShowcase(out Camera cam)
    {
        var scene = new Scene { Name = "GraphShowcase" };
        scene.SuppressChanged = true;
        RtAddFloor(scene, new Vector3(0f, 0f, 1.0f), new Vector3(18f, 1f, 18f));
        RtAddMesh(scene, "Custom Light Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Custom Light.mat", new Vector3(-2.25f, 1.02f, 0.55f), Vector3.zero, new Vector3(1.95f, 1.95f, 1.95f));
        RtAddMesh(scene, "Hologram Panel", "Assets/Models/Cube.obj", "Assets/Materials/Unshaded Hologram.mat", new Vector3(0.0f, 1.02f, 0.32f), new Vector3(0f, 18f, 0f), new Vector3(1.95f, 1.28f, 0.05f), castShadows: false);
        RtAddMesh(scene, "Displace Cutout Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Displace Cutout.mat", new Vector3(2.25f, 1.02f, 0.55f), Vector3.zero, new Vector3(1.85f, 1.85f, 1.85f));
        RtAddMesh(scene, "Inside Out Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Inside Out.mat", new Vector3(0.1f, 0.6f, 1.85f), new Vector3(0f, 28f, 0f), new Vector3(1.0f, 1.0f, 1.0f), castShadows: false);
        RtAddDirectional(scene, "Studio Key", new Vector3(0.42f, -0.72f, 0.55f), new Color(1.0f, 0.95f, 0.86f), 3.0f, true);
        RtAddDirectional(scene, "Studio Fill", new Vector3(-0.62f, -0.28f, 0.73f), new Color(0.55f, 0.68f, 1.0f), 0.5f, false);
        RtAddPoint(scene, "Warm Accent", new Vector3(-2.8f, 1.3f, -1.2f), new Color(1.0f, 0.6f, 0.3f), 6.0f, 7.0f);
        RtAddPoint(scene, "Cyan Accent", new Vector3(2.9f, 1.25f, -1.0f), new Color(0.3f, 0.68f, 1.0f), 5.0f, 7.0f);
        cam = RtAddCamera(scene, new Vector3(0.0f, 1.64f, -6.35f), new Vector3(0.0f, 1.18f, 0.55f), 38f);
        scene.SuppressChanged = false;
        return scene;
    }

    /// <summary>R3 lighting studio: HDRI environment map (Studio.hdr: sky + SH9 diffuse + roughness specular IBL), a shadow-casting
    /// point light (cube shadow atlas on the floor), analytic height fog and the Khronos Neutral tone mapper.</summary>
    static Scene BuildLightingStudio(out Camera cam)
    {
        var scene = new Scene { Name = "LightingStudio" };
        scene.SuppressChanged = true;
        // light matte plaster floor so the point-light shadow pool reads clearly
        RtAddMesh(scene, "Studio Floor", "Assets/Models/Plane.obj", "Assets/Materials/Studio Plaster.mat", new Vector3(0f, 0f, 0.9f), Vector3.zero, new Vector3(20f, 1f, 20f), castShadows: false);
        RtAddMesh(scene, "Chrome Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Chrome.mat", new Vector3(-2.05f, 1.05f, 0.35f), Vector3.zero, new Vector3(2.1f, 2.1f, 2.1f));
        RtAddMesh(scene, "Gold Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Gold.mat", new Vector3(2.05f, 0.95f, 0.35f), Vector3.zero, new Vector3(1.9f, 1.9f, 1.9f));
        RtAddMesh(scene, "Wood Cube", "Assets/Models/Cube.obj", "Assets/Materials/Wood Planks.mat", new Vector3(0.05f, 0.85f, 1.65f), new Vector3(0f, 24f, 0f), new Vector3(1.15f, 1.7f, 1.15f));
        // vertex-displaced cutout Shader Graph torus: casts a striped point-light shadow through the graph's fs_point pipeline
        RtAddMesh(scene, "Cutout Torus", "Assets/Models/Torus.obj", "Assets/Materials/Displace Cutout.mat", new Vector3(-3.0f, 0.42f, -0.35f), new Vector3(0f, 40f, 0f), new Vector3(0.62f, 0.72f, 0.62f));
        // shadow-casting warm point light above the scene (cube shadow atlas: radial shadows on the floor + self-shadowing)
        var pl = RtAddPoint(scene, "Warm Point Shadow", new Vector3(0.3f, 2.2f, 1.5f), new Color(1.0f, 0.76f, 0.5f), 26.0f, 8.5f);
        pl.GetComponent<Light>().CastShadows = true;
        RtAddPoint(scene, "Cool Fill", new Vector3(3.6f, 1.5f, -1.8f), new Color(0.35f, 0.62f, 1.0f), 5.0f, 7.5f);
        RtAddDirectional(scene, "Soft Key", new Vector3(0.42f, -0.62f, 0.66f), new Color(1.0f, 0.94f, 0.86f), 1.0f, false);
        cam = RtAddCamera(scene, new Vector3(0.0f, 2.05f, -6.6f), new Vector3(0.05f, 0.95f, 0.75f), 38f);
        // scene-level lighting travels with the saved .scene asset (HDRI environment, height fog, Neutral tonemap)
        scene.Lighting = new SceneLighting
        {
            EnvironmentGuid = AssetDatabase.GetGuid("Assets/Textures/Studio.hdr"),
            EnvironmentIntensity = 0.9f, EnvironmentRotation = 25f,
            HeightFogDensity = 0.09f, HeightFogBaseHeight = 0f, HeightFogFalloff = 0.55f, TonemapMode = 1,
        };
        scene.SuppressChanged = false;
        return scene;
    }

    /// <summary>R5 scale showcase: a 5x3 grid of identical crates (one automatically instanced batch), an occluder wall and a row
    /// of gold spheres hidden behind it (GPU Hi-Z occlusion culling skips their indirect draws).</summary>
    static Scene BuildScalePlaza(out Camera cam)
    {
        var scene = new Scene { Name = "ScalePlaza" };
        scene.SuppressChanged = true;
        RtAddMesh(scene, "Plaza Floor", "Assets/Models/Plane.obj", "Assets/Materials/Studio Plaster.mat", new Vector3(0f, 0f, 2f), Vector3.zero, new Vector3(24f, 1f, 24f), castShadows: false);
        // one instanced batch of 15 identical wood crates (same mesh/material/tint/cast flags, different transforms)
        for (int ix = 0; ix < 5; ix++)
            for (int iz = 0; iz < 3; iz++)
                RtAddMesh(scene, $"Crate {ix}_{iz}", "Assets/Models/Cube.obj", "Assets/Materials/Wood Planks.mat",
                    new Vector3(-2.6f + ix * 1.15f, 0.45f, -2.3f + iz * 1.05f), new Vector3(0f, 10f * ix, 0f), new Vector3(0.78f, 0.9f, 0.78f));
        // occluder wall
        RtAddMesh(scene, "Occluder Wall", "Assets/Models/Cube.obj", "Assets/Materials/Studio Plaster.mat", new Vector3(0f, 1.7f, 3.3f), Vector3.zero, new Vector3(12f, 3.6f, 0.5f), castShadows: false);
        // five gold spheres completely hidden behind the wall: unique tints keep each sphere its own draw so every one is Hi-Z culled
        for (int i = 0; i < 5; i++)
        {
            var hs = RtAddMesh(scene, $"Hidden Sphere {i}", "Assets/Models/Sphere.obj", "Assets/Materials/Gold.mat", new Vector3(-2.4f + i * 1.2f, 0.55f, 4.9f), Vector3.zero, new Vector3(0.85f, 0.85f, 0.85f));
            hs.GetComponent<MeshRenderer>().Tint = new Color(1f, 0.82f + i * 0.03f, 0.55f + i * 0.05f, 1f);
        }
        RtAddMesh(scene, "Chrome Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Chrome.mat", new Vector3(3.55f, 0.92f, 0.9f), Vector3.zero, new Vector3(1.84f, 1.84f, 1.84f));
        RtAddDirectional(scene, "Sun", new Vector3(0.45f, -0.72f, 0.52f), new Color(1.0f, 0.95f, 0.87f), 2.7f, true);
        RtAddPoint(scene, "Cool Fill", new Vector3(-3.4f, 2.5f, -1.6f), new Color(0.55f, 0.7f, 1.0f), 8f, 10f);
        RtAddPoint(scene, "Warm Rim", new Vector3(3.2f, 2.0f, 2.2f), new Color(1.0f, 0.65f, 0.35f), 6f, 9f);
        cam = RtAddCamera(scene, new Vector3(0.0f, 2.35f, -7.0f), new Vector3(0.0f, 1.25f, 1.2f), 42f);
        scene.SuppressChanged = false;
        return scene;
    }

    /// <summary>R5 LOD showcase: two LOD groups (Torus -> Sphere -> Cube, thresholds 0.5 / 0.35). The near object selects level 0,
    /// the far object drops to the lowest level.</summary>
    static Scene BuildLodField(out Camera cam, out LODGroup nearLod, out LODGroup farLod)
    {
        var scene = new Scene { Name = "LodField" };
        scene.SuppressChanged = true;
        RtAddMesh(scene, "LOD Floor", "Assets/Models/Plane.obj", "Assets/Materials/Studio Plaster.mat", new Vector3(0f, 0f, 2f), Vector3.zero, new Vector3(24f, 1f, 24f), castShadows: false);
        string torus = AssetDatabase.GetGuid("Assets/Models/Torus.obj"), sphere = AssetDatabase.GetGuid("Assets/Models/Sphere.obj"), cube = AssetDatabase.GetGuid("Assets/Models/Cube.obj");
        LODGroup MakeLod(Scene sc, string name, Vector3 pos, float scale, float[] th)
        {
            var go = RtAddMesh(sc, name, "Assets/Models/Torus.obj", "Assets/Materials/Chrome.mat", pos, new Vector3(0f, 25f, 0f), new Vector3(scale, scale, scale));
            var lg = (LODGroup)go.AddComponent(new LODGroup { MaterialGuid = AssetDatabase.GetGuid("Assets/Materials/Chrome.mat") });
            lg.Levels.Add(new LodLevel { MeshGuid = torus, ScreenRelativeTransitionHeight = th[0] });
            lg.Levels.Add(new LodLevel { MeshGuid = sphere, ScreenRelativeTransitionHeight = th[1] });
            lg.Levels.Add(new LodLevel { MeshGuid = cube, ScreenRelativeTransitionHeight = 0.0f });
            return lg;
        }
        nearLod = MakeLod(scene, "LOD Near", new Vector3(-1.55f, 1.1f, -0.4f), 1.7f, new[] { 0.5f, 0.35f });
        farLod = MakeLod(scene, "LOD Far", new Vector3(1.75f, 1.0f, 5.6f), 1.15f, new[] { 0.5f, 0.35f });
        RtAddDirectional(scene, "Key", new Vector3(0.45f, -0.72f, 0.52f), new Color(1.0f, 0.95f, 0.87f), 2.6f, true);
        RtAddPoint(scene, "Rim", new Vector3(-3.0f, 2.2f, 2.5f), new Color(0.5f, 0.68f, 1.0f), 7f, 10f);
        cam = RtAddCamera(scene, new Vector3(0.0f, 1.85f, -6.4f), new Vector3(0.0f, 1.1f, 1.0f), 40f);
        scene.SuppressChanged = false;
        return scene;
    }

    /// <summary>R6 material ecosystem showcase: keyword-variant spheres (GLOW / PULSE), a Custom Function graph sphere, a projected
    /// decal on the floor, an analytic GPU particle emitter and the Film Post full-screen post-process graph.</summary>
    static Scene BuildMaterialShowcase(out Camera cam)
    {
        var scene = new Scene { Name = "MaterialShowcase" };
        scene.SuppressChanged = true;
        RtAddMesh(scene, "Showcase Floor", "Assets/Models/Plane.obj", "Assets/Materials/Studio Plaster.mat", new Vector3(0f, 0f, 1.5f), Vector3.zero, new Vector3(20f, 1f, 20f), castShadows: false);
        RtAddMesh(scene, "Glow On Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Keyword Glow On.mat", new Vector3(-2.35f, 0.72f, 0.7f), Vector3.zero, new Vector3(1.4f, 1.4f, 1.4f));
        RtAddMesh(scene, "Glow Pulse Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Keyword Glow Pulse.mat", new Vector3(-0.75f, 0.72f, 0.4f), Vector3.zero, new Vector3(1.4f, 1.4f, 1.4f));
        RtAddMesh(scene, "Glow Off Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Keyword Glow Off.mat", new Vector3(0.85f, 0.72f, 0.4f), Vector3.zero, new Vector3(1.4f, 1.4f, 1.4f));
        RtAddMesh(scene, "Custom Function Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Custom Function.mat", new Vector3(2.45f, 0.72f, 0.7f), Vector3.zero, new Vector3(1.4f, 1.4f, 1.4f));
        RtAddMesh(scene, "Crate", "Assets/Models/Cube.obj", "Assets/Materials/Wood Planks.mat", new Vector3(-3.15f, 0.55f, 2.35f), new Vector3(0f, 24f, 0f), new Vector3(1.1f, 1.1f, 1.1f));
        // projected decal on the floor in front of the spheres
        var dg = scene.CreateGameObject("Floor Decal");
        dg.Transform.LocalPosition = new Vector3(0.05f, 0.02f, -0.55f);
        dg.Transform.LocalRotation = Quaternion.Euler(0f, 0f, 0f);
        dg.Transform.LocalScale = new Vector3(1.7f, 1.5f, 2.6f);
        var dec = (DecalRenderer)dg.AddComponent(new DecalRenderer
        {
            AlbedoMap = AssetDatabase.GetGuid("Assets/Textures/Checker.png"),
            Color = new Color(1f, 0.55f, 0.2f, 0.95f), Opacity = 0.95f, EdgeFade = 0.12f
        });
        _ = dec;
        // particle fountain left of the spheres
        var pg = scene.CreateGameObject("Spark Emitter");
        pg.Transform.LocalPosition = new Vector3(-3.35f, 0.15f, -0.35f);
        pg.AddComponent(new ParticleSystem
        {
            MaxParticles = 72, Duration = 1.6f, EmissionRate = 46f, Lifetime = 1.25f, Speed = 2.1f, Spread = 0.35f,
            StartSize = 0.085f, EndSize = 0.01f, Gravity = new Vector3(0f, -1.1f, 0f),
            StartColor = new Color(1f, 0.82f, 0.35f, 1f), EndColor = new Color(1f, 0.3f, 0.1f, 0f), Additive = true
        });
        RtAddDirectional(scene, "Key", new Vector3(0.45f, -0.72f, 0.52f), new Color(1f, 0.94f, 0.86f), 2.1f, true);
        RtAddPoint(scene, "Cool Fill", new Vector3(2.8f, 2.2f, -1.5f), new Color(0.45f, 0.65f, 1f), 7f, 9f);
        cam = RtAddCamera(scene, new Vector3(0.0f, 2.15f, -6.3f), new Vector3(0.0f, 0.95f, 0.75f), 40f);
        scene.SuppressChanged = false;
        return scene;
    }

    static void ApplyMaterialShowcaseSettings(RenderSettings st)
    {
        st.Exposure = 0.95f; st.TonemapMode = 1;
        st.PostGraphGuid = AssetDatabase.GetGuid("Assets/Shaders/Film Post.shadergraph");
    }

    /// <summary>R6 procedural sky showcase: Aurora Sky sky graph drives the skybox and is captured into the SH9 / reflection IBL.</summary>
    static Scene BuildSkyGraphScene(out Camera cam)
    {
        var scene = new Scene { Name = "SkyGraphShowcase" };
        scene.SuppressChanged = true;
        RtAddMesh(scene, "Sky Floor", "Assets/Models/Plane.obj", "Assets/Materials/Studio Plaster.mat", new Vector3(0f, 0f, 1f), Vector3.zero, new Vector3(22f, 1f, 22f), castShadows: false);
        RtAddMesh(scene, "Chrome Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Chrome.mat", new Vector3(-1.7f, 1.0f, 0.3f), Vector3.zero, new Vector3(2.0f, 2.0f, 2.0f));
        RtAddMesh(scene, "Gold Sphere", "Assets/Models/Sphere.obj", "Assets/Materials/Gold.mat", new Vector3(1.7f, 0.95f, 0.3f), Vector3.zero, new Vector3(1.9f, 1.9f, 1.9f));
        RtAddMesh(scene, "Wood Cube", "Assets/Models/Cube.obj", "Assets/Materials/Wood Planks.mat", new Vector3(0.0f, 0.75f, 1.4f), new Vector3(0f, 24f, 0f), new Vector3(1.1f, 1.5f, 1.1f));
        RtAddDirectional(scene, "Moon Key", new Vector3(0.35f, -0.55f, 0.6f), new Color(0.75f, 0.85f, 1f), 1.35f, false);
        cam = RtAddCamera(scene, new Vector3(0f, 1.9f, -6.2f), new Vector3(0f, 1.35f, 0.6f), 40f);
        scene.SuppressChanged = false;
        return scene;
    }

    static void ApplySkyGraphSettings(RenderSettings st)
    {
        st.Exposure = 0.9f; st.TonemapMode = 1;
        st.FogDensity = 0f; st.HeightFogDensity = 0f;
        st.SkyGraphGuid = AssetDatabase.GetGuid("Assets/Shaders/Aurora Sky.shadergraph");
    }

    /// <summary>Editor showcase for the R6 material ecosystem scene + Rendering Debugger panel (--demo-ui 34).</summary>
    void InitMaterialShowcaseDemo()
    {
        var scene = BuildMaterialShowcase(out _);
        scene.Lighting.PostGraphGuid = AssetDatabase.GetGuid("Assets/Shaders/Film Post.shadergraph");
        scene.Lighting.TonemapMode = 1;
        AssignScene(scene);
        Dock.OpenPanel("debugger");
        Dock.Activate("debugger");
        ResetSceneCamera(new Vector3(0.0f, 1.1f, 0.75f), 0f, 4.5f, 7.4f);
        ResetUndoBaseline();
        Input.SetMouse(new Vector2(8, 8));
    }

    /// <summary>Editor showcase for the R5 LOD field scene (--demo-ui 33).</summary>
    void InitLodFieldDemo()
    {
        var scene = BuildLodField(out _, out _, out _);
        AssignScene(scene);
        ResetSceneCamera(new Vector3(0.0f, 1.35f, 1.0f), 0f, 4.5f, 7.4f);
        ResetUndoBaseline();
        Input.SetMouse(new Vector2(8, 8));
    }

    /// <summary>Editor showcase for the R5 scale plaza scene (--demo-ui 32).</summary>
    void InitScalePlazaDemo()
    {
        var scene = BuildScalePlaza(out _);
        AssignScene(scene);
        ResetSceneCamera(new Vector3(0.05f, 1.25f, 1.2f), 0f, 4.5f, 8.2f);
        ResetUndoBaseline();
        Input.SetMouse(new Vector2(8, 8));
    }

    /// <summary>Applies the R3 lighting studio settings (HDRI environment, height fog, Neutral tonemap) to a RenderSettings instance.</summary>
    static void ApplyLightingStudioSettings(RenderSettings st)
    {
        st.EnvironmentGuid = AssetDatabase.GetGuid("Assets/Textures/Studio.hdr");
        st.EnvironmentIntensity = 0.9f;
        st.EnvironmentRotation = 25f;
        st.FogDensity = 0.010f;
        st.HeightFogDensity = 0.09f;
        st.HeightFogBaseHeight = 0f;
        st.HeightFogFalloff = 0.55f;
        st.TonemapMode = 1; // Khronos PBR Neutral
        st.Exposure = 0.74f;
        st.Contrast = 1.10f;
        st.Saturation = 1.04f;
        st.ShadowStrength = 0.9f;
        st.PointShadowResolution = 512;
    }

    /// <summary>R4 post-processing showcase: lighting studio with TAA, SSR, histogram auto exposure and the film-warm 3D LUT
    /// enabled through Scene.Lighting (--demo-ui 31).</summary>
    void InitPostFxDemo()
    {
        var scene = BuildLightingStudio(out _);
        scene.Lighting.Taa = true;
        scene.Lighting.AutoExposure = true;
        scene.Lighting.Ssr = true;
        scene.Lighting.SsrIntensity = 1.0f;
        scene.Lighting.SsrMaxDistance = 14f;
        scene.Lighting.LutGuid = AssetDatabase.GetGuid("Assets/Luts/Film Warm.cube");
        scene.Lighting.LutIntensity = 0.8f;
        AssignScene(scene);
        ResetSceneCamera(new Vector3(0.05f, 1.1f, 0.55f), 0f, 4.5f, 7.2f);
        ResetUndoBaseline();
        Input.SetMouse(new Vector2(8, 8));
    }

    /// <summary>Editor showcase for the lighting studio scene (--demo-ui 30): replaces the in-memory scene, never saves.</summary>
    void InitLightingStudioDemo()
    {
        var scene = BuildLightingStudio(out _);
        AssignScene(scene);
        ResetSceneCamera(new Vector3(0.05f, 1.1f, 0.55f), 0f, 4.5f, 7.2f);
        ResetUndoBaseline();
        Input.SetMouse(new Vector2(8, 8));
    }

    /// <summary>Professional test scenes built from the downloaded Khronos glTF sample assets: Sponza (architectural benchmark)
    /// and a PBR material lineup (DamagedHelmet / BoomBox / WaterBottle). Written once as real .scene assets so they can be
    /// opened from the Project panel / Scene inspector like SampleScene.</summary>
    void EnsureProfessionalScenes()
    {
        try
        {
            string dir = Path.Combine(ProjectRoot, "Assets", "Scenes");
            Directory.CreateDirectory(dir);
            bool wrote = false;
            SeedShowcaseScene("Assets/Scenes/Sponza Atrium.scene", "a1b2c3d4e5f60718293a4b5c6d7e8f51", () => BuildSponzaAtrium(out _), ref wrote);
            SeedShowcaseScene("Assets/Scenes/PBR Lineup.scene", "a1b2c3d4e5f60718293a4b5c6d7e8f61", () => BuildPbrLineup(out _), ref wrote);
            if (wrote) AssetDatabase.Refresh();
        }
        catch (Exception ex) { Debug.LogWarning("Professional scene export failed: " + ex.Message); }
    }

    /// <summary>Instantiates a downloaded Khronos glTF model scaled to the given world height and resting on the floor (y = 0).</summary>
    static GameObject AddModelOnFloor(Scene scene, string relPath, string name, Vector2 xz, float targetHeight, float yawDeg, float scaleFactor = 1f)
    {
        string guid = AssetDatabase.GetGuid(relPath);
        var model = string.IsNullOrEmpty(guid) ? null : AssetDatabase.LoadModel(guid);
        if (model?.Mesh == null) { Debug.LogWarning("Model asset missing: " + relPath); return null; }
        float scale = targetHeight * scaleFactor / MathF.Max(0.001f, model.Mesh.Bounds.size.y);
        return ModelInstance.Instantiate(scene, guid, null, new Vector3(xz.x, targetHeight * 0.5f, xz.y), Quaternion.Euler(0f, yawDeg, 0f), scale, name);
    }

    /// <summary>Khronos Sponza architectural benchmark: 25 PBR materials / 103 sub-meshes (JPG+PNG textures), sunbeam shadow
    /// cascades, warm point light cube shadows, HDRI ambient, SSAO, SSR, TAA, height fog, Film Post graph and dust particles.</summary>
    static Scene BuildSponzaAtrium(out Camera cam)
    {
        var scene = new Scene { Name = "SponzaAtrium" };
        scene.SuppressChanged = true;
        string sponzaGuid = AssetDatabase.GetGuid("Assets/Models/Sponza/Sponza.gltf");
        if (!string.IsNullOrEmpty(sponzaGuid))
            ModelInstance.Instantiate(scene, sponzaGuid, null, Vector3.zero, Quaternion.identity, 1f, "Sponza");
        RtAddDirectional(scene, "Sunbeam Key", new Vector3(0.32f, -0.78f, 0.54f), new Color(1f, 0.86f, 0.68f), 3.6f, true);
        RtAddDirectional(scene, "Cool Sky Fill", new Vector3(-0.45f, -0.35f, -0.82f), new Color(0.5f, 0.62f, 0.9f), 0.42f, false);
        var warm = RtAddPoint(scene, "Atrium Lantern", new Vector3(0f, 4.4f, -1.2f), new Color(1f, 0.68f, 0.4f), 30f, 19f);
        if (warm != null) warm.GetComponent<Light>().CastShadows = true;
        var dust = scene.CreateGameObject("Dust Motes");
        dust.Transform.LocalPosition = new Vector3(0f, 2.4f, 0.5f);
        dust.AddComponent(new ParticleSystem
        {
            MaxParticles = 56, Duration = 7f, EmissionRate = 8f, Lifetime = 6f, Speed = 0.28f, Spread = 0.9f,
            StartSize = 0.035f, EndSize = 0.018f, Gravity = new Vector3(0f, 0.02f, 0f),
            StartColor = new Color(1f, 0.86f, 0.62f, 0.32f), EndColor = new Color(1f, 0.72f, 0.45f, 0f), Additive = true
        });
        cam = RtAddCamera(scene, new Vector3(-9.6f, 1.68f, -0.35f), new Vector3(5.5f, 2.25f, 0.25f), 62f);
        scene.Lighting = new SceneLighting
        {
            EnvironmentGuid = AssetDatabase.GetGuid("Assets/Textures/Studio.hdr"), EnvironmentIntensity = 0.86f, EnvironmentRotation = 30f,
            HeightFogDensity = 0.03f, HeightFogBaseHeight = 0f, HeightFogFalloff = 0.35f, TonemapMode = 1,
            Taa = true, Ssr = true, SsrIntensity = 0.75f, SsrMaxDistance = 14f,
            PostGraphGuid = AssetDatabase.GetGuid("Assets/Shaders/Film Post.shadergraph"),
            HasViewHint = true, ViewTarget = new Vector3(0.5f, 2.1f, 0f), ViewYaw = 90f, ViewPitch = 4.5f, ViewDist = 9.0f
        };
        scene.SuppressChanged = false;
        return scene;
    }

    static void ApplySponzaSettings(RenderSettings st)
    {
        st.EnvironmentGuid = AssetDatabase.GetGuid("Assets/Textures/Studio.hdr");
        st.EnvironmentIntensity = 0.86f; st.EnvironmentRotation = 30f;
        st.FogDensity = 0.0025f; st.HeightFogDensity = 0.03f; st.HeightFogBaseHeight = 0f; st.HeightFogFalloff = 0.35f;
        st.TonemapMode = 1; st.Exposure = 1.08f; st.Contrast = 1.06f; st.Saturation = 1.04f;
        st.ShadowResolution = 2048; st.ShadowDistance = 40f; st.CascadeCount = 4; st.ShadowStrength = 0.94f;
        st.PointShadowResolution = 512;
        st.Ssao = true; st.SsaoIntensity = 1.25f; st.SsaoRadius = 0.75f;
        st.Ssr = true; st.SsrIntensity = 0.75f; st.SsrMaxDistance = 14f; st.SsrSteps = 32f; st.SsrThickness = 0.25f;
        st.Taa = true; st.TaaBlend = 0.12f;
        st.PostGraphGuid = AssetDatabase.GetGuid("Assets/Shaders/Film Post.shadergraph");
    }

    /// <summary>Khronos PBR material lineup: DamagedHelmet (5 embedded JPEG textures), BoomBox and WaterBottle on a glossy studio
    /// floor with HDRI IBL, SSR reflections, cascade shadows, TAA, Neutral tonemap and the film-warm 3D LUT.</summary>
    static Scene BuildPbrLineup(out Camera cam)
    {
        var scene = new Scene { Name = "PbrLineup" };
        scene.SuppressChanged = true;
        RtAddMesh(scene, "Gloss Floor", "Assets/Models/Plane.obj", "Assets/Materials/Studio Gloss Floor.mat", new Vector3(0f, 0f, 1.0f), Vector3.zero, new Vector3(26f, 1f, 26f), castShadows: false);
        AddModelOnFloor(scene, "Assets/Models/DamagedHelmet/DamagedHelmet.glb", "DamagedHelmet", new Vector2(-1.85f, 0.35f), 1.55f, 24f, 0.9f);
        AddModelOnFloor(scene, "Assets/Models/BoomBox/BoomBox.glb", "BoomBox", new Vector2(0.1f, 0.55f), 1.05f, -22f, 1f);
        AddModelOnFloor(scene, "Assets/Models/WaterBottle/WaterBottle.glb", "WaterBottle", new Vector2(1.9f, 0.25f), 1.5f, 16f, 1f);
        RtAddDirectional(scene, "Key Light", new Vector3(0.42f, -0.72f, 0.55f), new Color(1f, 0.95f, 0.88f), 2.05f, true);
        RtAddDirectional(scene, "Rim Light", new Vector3(-0.3f, -0.22f, -0.93f), new Color(0.45f, 0.65f, 1f), 0.85f, false);
        RtAddPoint(scene, "Cool Fill", new Vector3(2.8f, 1.9f, -1.7f), new Color(0.4f, 0.6f, 1f), 6f, 9f);
        RtAddPoint(scene, "Warm Accent", new Vector3(-2.8f, 1.6f, 1.6f), new Color(1f, 0.62f, 0.34f), 6f, 8f);
        cam = RtAddCamera(scene, new Vector3(0f, 1.5f, -5.2f), new Vector3(0f, 0.86f, 0.45f), 37f);
        scene.Lighting = new SceneLighting
        {
            EnvironmentGuid = AssetDatabase.GetGuid("Assets/Textures/Studio.hdr"), EnvironmentIntensity = 0.9f, EnvironmentRotation = 15f,
            TonemapMode = 1, Taa = true, Ssr = true, SsrIntensity = 1.0f, SsrMaxDistance = 12f,
            LutGuid = AssetDatabase.GetGuid("Assets/Luts/Film Warm.cube"), LutIntensity = 0.35f,
            HasViewHint = true, ViewTarget = new Vector3(0f, 0.86f, 0.45f), ViewYaw = 0f, ViewPitch = 6.4f, ViewDist = 5.7f
        };
        scene.SuppressChanged = false;
        return scene;
    }

    static void ApplyPbrLineupSettings(RenderSettings st)
    {
        st.EnvironmentGuid = AssetDatabase.GetGuid("Assets/Textures/Studio.hdr");
        st.EnvironmentIntensity = 0.9f; st.EnvironmentRotation = 15f;
        st.FogDensity = 0f; st.HeightFogDensity = 0f;
        st.TonemapMode = 1; st.Exposure = 1.0f; st.Contrast = 1.05f; st.Saturation = 1.05f;
        st.ShadowResolution = 2048; st.ShadowDistance = 30f; st.CascadeCount = 4;
        st.Ssao = true; st.Ssr = true; st.SsrIntensity = 1.0f; st.SsrMaxDistance = 12f; st.SsrSteps = 30f; st.SsrThickness = 0.22f;
        st.Taa = true; st.TaaBlend = 0.12f;
        st.LutGuid = AssetDatabase.GetGuid("Assets/Luts/Film Warm.cube"); st.LutIntensity = 0.35f;
    }

    /// <summary>Editor showcase for the Khronos PBR material lineup scene (--demo-ui 36).</summary>
    void InitPbrLineupDemo()
    {
        var scene = BuildPbrLineup(out _);
        AssignScene(scene);
        ResetSceneCamera(scene.Lighting.ViewTarget, scene.Lighting.ViewYaw, scene.Lighting.ViewPitch, scene.Lighting.ViewDist);
        ResetUndoBaseline();
        Input.SetMouse(new Vector2(8, 8));
    }

    /// <summary>Editor showcase for the Khronos Sponza atrium scene (--demo-ui 35).</summary>
    void InitSponzaAtriumDemo()
    {
        var scene = BuildSponzaAtrium(out _);
        AssignScene(scene);
        ResetSceneCamera(new Vector3(0.5f, 2.1f, 0f), 90f, 4.5f, 9.0f);
        ResetUndoBaseline();
        Input.SetMouse(new Vector2(8, 8));
    }

    void SeedShowcaseScene(string rel, string guid, Func<Scene> build, ref bool wrote)
    {
        string full = Path.Combine(ProjectRoot, rel);
        if (File.Exists(full)) return;
        var scene = build();
        File.WriteAllText(full, SceneSerializer.Save(scene));
        File.WriteAllText(full + ".meta", "{\n  \"guid\": \"" + guid + "\",\n  \"importer\": \".sceneImporter\"\n}");
        wrote = true;
        Debug.Log("Created showcase scene asset: " + rel);
    }

    /// <summary>Editor showcase for the PBR reference scene (--demo-ui 27): replaces the in-memory scene, never saves.</summary>
    void InitRenderShowcaseDemo()
    {
        var scene = BuildPbrShowcase(out _);
        AssignScene(scene);
        var root = scene.Find("OrionPBR");
        if (root != null) Select(root);
        ResetSceneCamera(new Vector3(0.05f, 1.15f, 0.7f), -2f, 9f, 6.8f);
        ResetUndoBaseline();
        Input.SetMouse(new Vector2(8, 8));
    }

    // ---- golden regression runner
    void RunRenderTest(bool writeGolden)
    {
        Directory.CreateDirectory(RenderGoldenDir);
        var scenarios = new List<(string name, Func<(Scene scene, Camera cam)> build, Action verify, Action<RenderSettings> configure)>
        {
            ("pbr_showcase", () => { var s = BuildPbrShowcase(out var c); return (s, c); }, null, null),
            ("orb_closeup", () => { var s = BuildOrbCloseup(out var c); return (s, c); }, null, null),
            ("graph_stages", () => { var s = BuildGraphShowcase(out var c); return (s, c); }, () =>
            {
                foreach (var path in new[] { "Assets/Shaders/Custom Light.shadergraph", "Assets/Shaders/Unshaded Hologram.shadergraph", "Assets/Shaders/Displace Cutout.shadergraph", "Assets/Shaders/Inside Out.shadergraph" })
                {
                    var ge = AssetDatabase.GetEntryByPath(path);
                    string err = ge != null ? Renderer.GetGraphShaderError(ge.Guid) : "asset missing";
                    string gerr = ge != null ? Renderer.GetGraphGeometryError(ge.Guid) : "asset missing";
                    Debug.Log($"RENDERTEST graph {path}: forward={(Renderer.IsGraphShaderCompiled(ge?.Guid ?? "") ? "OK" : "FAIL " + err)} geometry={(Renderer.IsGraphGeometryReady(ge?.Guid ?? "") ? "OK" : "FAIL " + gerr)}");
                    if (!Renderer.IsGraphShaderCompiled(ge?.Guid ?? "") || !Renderer.IsGraphGeometryReady(ge?.Guid ?? ""))
                        throw new Exception($"graph '{path}' failed to compile (forward: {err} | geometry: {gerr})");
                }
            }, null),
            ("lighting_studio", () => { var s = BuildLightingStudio(out var c); return (s, c); }, () =>
            {
                if (Renderer.LastPointShadowLights != 1) throw new Exception($"expected 1 point shadow light, got {Renderer.LastPointShadowLights}");
                Debug.Log($"RENDERTEST ok: lighting_studio rendered 1 point-light shadow atlas + HDRI environment + height fog (Neutral tonemap)");
            }, ApplyLightingStudioSettings),
            ("post_fx", () => { var s = BuildLightingStudio(out var c); return (s, c); }, () =>
            {
                foreach (var need in new[] { "SSR", "TAA", "AutoExposureHistogram", "AutoExposureAdapt" })
                    if (!LastPassNames.Contains(need)) throw new Exception($"expected pass '{need}' in post_fx render (got: {string.Join(", ", LastPassNames)})");
                Debug.Log("RENDERTEST ok: post_fx rendered TAA + SSR + histogram auto exposure + film-warm 3D LUT");
            }, st =>
            {
                ApplyLightingStudioSettings(st);
                st.Exposure = 0.95f;
                st.Taa = true; st.TaaBlend = 0.2f;
                st.Ssr = true; st.SsrIntensity = 1.0f; st.SsrMaxDistance = 14f; st.SsrSteps = 32f; st.SsrThickness = 0.25f;
                st.AutoExposure = true; st.AutoExposureKey = 0.30f; st.AutoExposureMin = 0.75f; st.AutoExposureMax = 2.5f;
                st.LutGuid = AssetDatabase.GetGuid("Assets/Luts/Film Warm.cube"); st.LutIntensity = 0.8f;
            }),
            ("debug_view", () => { var s = BuildPbrShowcase(out var c); return (s, c); }, null, st => { st.DebugView = 3; }),
            ("material_showcase", () => { var s = BuildMaterialShowcase(out var c); return (s, c); }, () =>
            {
                foreach (var need in new[] { "Decals", "Particles", "PostGraph" })
                    if (!LastPassNames.Contains(need)) throw new Exception($"expected pass '{need}' in material_showcase render (got: {string.Join(", ", LastPassNames)})");
                if (!LastResult.PostGraphUsed) throw new Exception("Film Post graph did not compile / run");
                if (Renderer.LastDecalCount != 1 || Renderer.LastParticleSystems != 1) throw new Exception($"expected 1 decal + 1 particle emitter (got {Renderer.LastDecalCount}/{Renderer.LastParticleSystems})");
                Debug.Log("RENDERTEST ok: material_showcase rendered keyword variants + custom function + decal + GPU particles + Film Post graph");
            }, ApplyMaterialShowcaseSettings),
            ("sky_graph", () => { var s = BuildSkyGraphScene(out var c); return (s, c); }, () =>
            {
                var skyGuid = AssetDatabase.GetGuid("Assets/Shaders/Aurora Sky.shadergraph");
                if (!LastResult.SkyGraphUsed) throw new Exception("Aurora Sky graph did not compile / run");
                if (!Renderer.IsSkyGraphReady(skyGuid)) throw new Exception("sky graph not cached as ready: " + Renderer.GetSkyGraphError(skyGuid));
                Debug.Log("RENDERTEST ok: sky_graph rendered Aurora Sky skybox + captured SH9/mip IBL environment");
            }, ApplySkyGraphSettings),
            ("sponza_atrium", () => { var s = BuildSponzaAtrium(out var c); return (s, c); }, () =>
            {
                var sp = AssetDatabase.LoadModel(AssetDatabase.GetGuid("Assets/Models/Sponza/Sponza.gltf"));
                if (sp == null || sp.Mesh.SubMeshes.Count < 20 || sp.Materials.Count < 20)
                    throw new Exception($"Sponza import incomplete (sub-meshes={sp?.Mesh.SubMeshes.Count}, materials={sp?.Materials.Count})");
                foreach (var need in new[] { "TAA", "SSR", "PostGraph", "PointShadow0" })
                    if (!LastPassNames.Contains(need)) throw new Exception($"expected pass '{need}' in sponza_atrium render (got: {string.Join(", ", LastPassNames)})");
                Debug.Log($"RENDERTEST ok: sponza_atrium rendered Khronos Sponza ({sp.Mesh.VertexCount} verts, {sp.Mesh.SubMeshes.Count} sub-meshes, {sp.Materials.Count} materials) with sun shadows + point shadow + HDRI + SSR/TAA + Film Post");
            }, ApplySponzaSettings),
            ("pbr_lineup", () => { var s = BuildPbrLineup(out var c); return (s, c); }, () =>
            {
                var dh = AssetDatabase.LoadModel(AssetDatabase.GetGuid("Assets/Models/DamagedHelmet/DamagedHelmet.glb"));
                var bb = AssetDatabase.LoadModel(AssetDatabase.GetGuid("Assets/Models/BoomBox/BoomBox.glb"));
                var wb = AssetDatabase.LoadModel(AssetDatabase.GetGuid("Assets/Models/WaterBottle/WaterBottle.glb"));
                if (dh?.Mesh == null || bb?.Mesh == null || wb?.Mesh == null) throw new Exception("Khronos PBR model assets failed to import");
                if (dh.Materials.Count < 1 || dh.Materials[0].AlbedoMap.Length == 0 || dh.Materials[0].EmissiveMap.Length == 0 || dh.Materials[0].NormalMap.Length == 0 || dh.Materials[0].OrmMap.Length == 0)
                    throw new Exception("DamagedHelmet material is missing PBR texture slots");
                foreach (var need in new[] { "TAA", "SSR" })
                    if (!LastPassNames.Contains(need)) throw new Exception($"expected pass '{need}' in pbr_lineup render (got: {string.Join(", ", LastPassNames)})");
                Debug.Log("RENDERTEST ok: pbr_lineup rendered DamagedHelmet + BoomBox + WaterBottle (Khronos glTF PBR, embedded JPEG textures transcoded) with HDRI + SSR + TAA + LUT");
            }, ApplyPbrLineupSettings),
            ("lod_switch", () => { var s = BuildLodField(out var c, out _, out _); return (s, c); }, () =>
            {
                var sc = LastSceneForVerify;
                var nl = sc?.Find("LOD Near")?.GetComponent<LODGroup>();
                var fl = sc?.Find("LOD Far")?.GetComponent<LODGroup>();
                Debug.Log($"RENDERTEST ok: lod_switch nearLod={nl?.CurrentLod} (h={nl?.CurrentScreenHeight:F3}) farLod={fl?.CurrentLod} (h={fl?.CurrentScreenHeight:F3})");
                if (nl == null || fl == null || nl.CurrentLod != 0 || fl.CurrentLod != 2)
                    throw new Exception($"LOD selection mismatch: near={nl?.CurrentLod} far={fl?.CurrentLod}");
            }, null),
            ("scale_plaza", () => { var s = BuildScalePlaza(out var c); return (s, c); }, () =>
            {
                foreach (var need in new[] { "DepthPrepass", "HiZBase", "HiZDown4", "HiZOcclusion" })
                    if (!LastPassNames.Contains(need)) throw new Exception($"expected pass '{need}' in scale_plaza render (got: {string.Join(", ", LastPassNames)})");
                var r = LastResult;
                uint culled = Renderer.ReadOcclusionCount(RenderViewId.GameView);
                Debug.Log($"RENDERTEST ok: scale_plaza instancedGroups={r.InstancedGroups} savedDrawCalls={r.SavedDrawCalls} indirectSlots={r.OcclusionTested} occludedByHiZ={culled} vertexStride={SceneRenderer.GpuVertexStride}B");
                if (r.InstancedGroups < 1 || r.SavedDrawCalls < 5) throw new Exception($"expected automatic instancing of the crate grid (groups={r.InstancedGroups}, saved={r.SavedDrawCalls})");
                if (r.OcclusionTested < 8) throw new Exception($"expected >= 8 indirect draw slots (got {r.OcclusionTested})");
                if (culled < 3) throw new Exception($"expected Hi-Z occlusion to cull the hidden gold spheres (culled={culled})");
            }, null),
        };
        int fail = 0, ok = 0;
        int gpuErr0 = Gpu.ValidationErrorCount;
        foreach (var sc in scenarios)
        {
            string goldenPath = Path.Combine(RenderGoldenDir, sc.name + ".png");
            try
            {
                var (scene, cam) = sc.build();
                LastSceneForVerify = scene;
                if (cam == null) { Debug.LogError($"RENDERTEST FAIL: {sc.name}: no camera"); fail++; continue; }
                var settings = RtSettings();
                sc.configure?.Invoke(settings);
                float rtTime = sc.name == "material_showcase" ? 0.85f : sc.name == "sponza_atrium" ? 1.7f : 0f;
                Renderer.RenderView(RenderViewId.GameView, cam, scene, RtWidth, RtHeight, settings, rtTime); // warm-up (pipelines, caches)
                var res = Renderer.RenderView(RenderViewId.GameView, cam, scene, RtWidth, RtHeight, settings, rtTime);
                LastPassNames = res.PassNames ?? Array.Empty<string>();
                LastResult = res;
                Gpu.Poll();
                byte[] rgba = Renderer.ReadbackFinal(RenderViewId.GameView, RtWidth, RtHeight);
                if (rgba == null || rgba.Length != RtWidth * RtHeight * 4) { Debug.LogError($"RENDERTEST FAIL: {sc.name}: GPU readback failed"); fail++; continue; }
                sc.verify?.Invoke();
                if (writeGolden)
                {
                    File.WriteAllBytes(goldenPath, PngCodec.Encode(RtWidth, RtHeight, rgba));
                    Debug.Log($"RENDERTEST golden written: {sc.name} ({RtWidth}x{RtHeight}, passes={res.PassesExecuted}, draws={res.DrawCalls}, objects={res.VisibleObjects}, lights={res.Lights})");
                    ok++;
                    continue;
                }
                if (!File.Exists(goldenPath)) { Debug.LogError($"RENDERTEST FAIL: {sc.name}: golden image missing ({goldenPath}) — run --render-golden"); fail++; continue; }
                var (gw, gh, golden) = PngCodec.Decode(File.ReadAllBytes(goldenPath));
                if (gw != RtWidth || gh != RtHeight) { Debug.LogError($"RENDERTEST FAIL: {sc.name}: golden size {gw}x{gh} != {RtWidth}x{RtHeight}"); fail++; continue; }
                long sum = 0; int max = 0, changed = 0;
                for (int i = 0; i < rgba.Length; i += 4)
                {
                    int dr = Math.Abs(rgba[i] - golden[i]), dg = Math.Abs(rgba[i + 1] - golden[i + 1]), db = Math.Abs(rgba[i + 2] - golden[i + 2]);
                    int m = Math.Max(dr, Math.Max(dg, db));
                    sum += dr + dg + db;
                    if (m > max) max = m;
                    if (m > 24) changed++;
                }
                int pixels = RtWidth * RtHeight;
                double meanAbs = sum / (double)(pixels * 3);
                double changedPct = changed * 100.0 / pixels;
                string line = $"{sc.name}: meanAbs={meanAbs:F3} changed>24={changedPct:F3}% max={max} passes={res.PassesExecuted} draws={res.DrawCalls} objects={res.VisibleObjects} lights={res.Lights}";
                if (meanAbs <= 1.5 && changedPct <= 1.5) { ok++; Debug.Log("RENDERTEST ok: " + line); }
                else
                {
                    fail++;
                    string actualPath = Path.Combine(RenderGoldenDir, "actual_" + sc.name + ".png");
                    File.WriteAllBytes(actualPath, PngCodec.Encode(RtWidth, RtHeight, rgba));
                    Debug.LogError("RENDERTEST FAIL: " + line + $" (actual saved to {actualPath})");
                }
            }
            catch (Exception ex) { fail++; Debug.LogError($"RENDERTEST FAIL: {sc.name}: {ex}"); }
        }
        // Scene view selection outline on the vertex-displaced cutout graph material (exercises the graph selection-mask pipeline)
        try
        {
            var selScene = BuildGraphShowcase(out var selCam);
            var selGo = selScene.Find("Displace Cutout Sphere");
            var selSet = RtSettings();
            selSet.ShowGrid = false; selSet.SelectionObject = selGo; selSet.SelectionThickness = 2f;
            Renderer.RenderView(RenderViewId.SceneView, selCam, selScene, 480, 270, selSet, 0.4f);
            var r2 = Renderer.RenderView(RenderViewId.SceneView, selCam, selScene, 480, 270, selSet, 0.4f);
            Debug.Log($"RENDERTEST ok: graph selection mask + outline rendered on displaced cutout sphere (passes={r2.PassesExecuted}, draws={r2.DrawCalls})");
        }
        catch (Exception ex) { fail++; Debug.LogError("RENDERTEST FAIL: graph selection mask: " + ex); }
        Gpu.Poll();
        int gpuErrs = Gpu.ValidationErrorCount - gpuErr0;
        if (gpuErrs > 0) { fail += gpuErrs; Debug.LogError($"RENDERTEST FAIL: {gpuErrs} WebGPU validation error(s) during render tests"); }
        Debug.Log(fail == 0
            ? $"RENDERTEST RESULT: PASS ({ok} scenario(s){(writeGolden ? ", golden written" : "")}, 0 WebGPU validation errors)"
            : $"RENDERTEST RESULT: FAIL ({fail})");
    }
}
