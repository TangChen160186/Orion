using System.Text;
using System.Text.Json;
using Orion.Assets;

namespace Orion.Editor;

/// <summary>Seeds the project with a Unity-like sample: textures, OBJ models, PBR materials, animation clips and a showcase scene.</summary>
public static class SampleContent
{
    public static void Ensure(string root)
    {
        string assets = Path.Combine(root, "Assets");
        if (File.Exists(Path.Combine(assets, "Scenes", "SampleScene.scene"))) return;
        Directory.CreateDirectory(Path.Combine(assets, "Textures"));
        Directory.CreateDirectory(Path.Combine(assets, "Models"));
        Directory.CreateDirectory(Path.Combine(assets, "Materials"));
        Directory.CreateDirectory(Path.Combine(assets, "Animations"));
        Directory.CreateDirectory(Path.Combine(assets, "Scenes"));

        CreateTextures(assets);
        CreateModels(assets);
        CreateMaterials(assets);
        CreateAnimations(assets);
        CreateScene(assets);
    }

    /// <summary>Seeds the showcase Shader Graph asset ("Rim Glow") and a material using it (created even for existing projects).</summary>
    public static void EnsureShaderSamples(string root)
    {
        try
        {
            string assets = Path.Combine(root, "Assets");
            string shaderDir = Path.Combine(assets, "Shaders");
            string graphPath = Path.Combine(shaderDir, "Rim Glow.shadergraph");
            if (!File.Exists(graphPath))
            {
                Directory.CreateDirectory(shaderDir);
                var g = ShaderGraphLibrary.CreateRimGraph("Rim Glow");
                WriteAsset(graphPath, g.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            string graphGuid = GuidOf(assets, "Shaders/Rim Glow.shadergraph");
            if (string.IsNullOrEmpty(graphGuid)) return;
            string matPath = Path.Combine(assets, "Materials", "Rim Glow.mat");
            if (!File.Exists(matPath))
            {
                Directory.CreateDirectory(Path.Combine(assets, "Materials"));
                string metal = GuidOf(assets, "Textures/MetalPanels.png");
                var m = new MaterialData { Name = "Rim Glow", Shader = graphGuid };
                if (!string.IsNullOrEmpty(metal)) m.Textures["_MainTex"] = metal;
                WriteAsset(matPath, m.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch (Exception ex) { Debug.LogWarning("Shader sample creation failed: " + ex.Message); }
    }

    /// <summary>Adds the imported RobotExpressive glTF model (with its skeletal animation clips) to the showcase SampleScene once.</summary>
    public static void EnsureRobotSample(string root)
    {
        try
        {
            string assets = Path.Combine(root, "Assets");
            string modelRel = "Assets/Models/RobotExpressive/RobotExpressive.glb";
            string sceneRel = "Assets/Scenes/SampleScene.scene";
            if (!File.Exists(Path.Combine(root, modelRel))) return;
            string sceneFull = Path.Combine(root, sceneRel);
            if (!File.Exists(sceneFull)) return;
            var modelEntry = AssetDatabase.GetEntryByPath(modelRel);
            if (modelEntry == null) return;
            var model = AssetDatabase.LoadModel(modelEntry.Guid);
            if (model == null || model.ClipNames.Count == 0) return;
            string json = File.ReadAllText(sceneFull);
            if (json.Contains("\"SkinnedMeshRenderer\"")) return;
            var scene = SceneSerializer.Load(json, sceneRel);
            scene.Name = "SampleScene";
            scene.SuppressChanged = true;
            string clip = ModelInstance.PreferredClipGuid(modelEntry.Guid, "Idle");
            float height = model.Mesh.Bounds.size.y;
            float scale = height > 0.01f ? Mathf.Clamp(1.85f / height, 0.05f, 5f) : 0.42f;
            ModelInstance.Instantiate(scene, modelEntry.Guid, clip, new Vector3(4.3f, 0.02f, 2.4f), Quaternion.Euler(0, 180, 0), scale, "Robot");
            scene.SuppressChanged = false;
            File.WriteAllText(sceneFull, SceneSerializer.Save(scene));
            Debug.Log("Added imported model 'Robot' to SampleScene");
        }
        catch (Exception ex) { Debug.LogWarning("Robot sample setup failed: " + ex.Message); }
    }

    // ---------------------------------------------------------------- textures
    static float Hash(int x, int y, int seed = 0)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + seed * 144665 + 1274126177);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xFFFFFF) / (float)0xFFFFFF;
    }

    static void SavePng(string path, int w, int h, Func<int, int, (float r, float g, float b)> f)
    {
        byte[] px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (r, g, b) = f(x, y);
                int o = (y * w + x) * 4;
                px[o] = (byte)(Mathf.Clamp01(r) * 255f); px[o + 1] = (byte)(Mathf.Clamp01(g) * 255f); px[o + 2] = (byte)(Mathf.Clamp01(b) * 255f); px[o + 3] = 255;
            }
        File.WriteAllBytes(path, PngCodec.Encode(w, h, px));
    }

    static void CreateTextures(string assets)
    {
        // Checker tiles (clean studio look)
        SavePng(Path.Combine(assets, "Textures", "Checker.png"), 512, 512, (x, y) =>
        {
            int cx = x / 64, cy = y / 64;
            bool light = ((cx + cy) & 1) == 0;
            float n = (Hash(x, y) - 0.5f) * 0.03f;
            return light ? (0.84f + n, 0.85f + n, 0.87f + n) : (0.16f + n, 0.18f + n, 0.22f + n);
        });

        // Bricks
        SavePng(Path.Combine(assets, "Textures", "Bricks.png"), 512, 512, (x, y) =>
        {
            int row = y / 64;
            int bx = (x + (row % 2) * 64) % 128;
            int by = y % 64;
            bool mortar = bx < 6 || by < 6;
            if (mortar) { float n = Hash(x, y) * 0.06f; return (0.34f + n, 0.33f + n, 0.32f + n); }
            int brickId = row * 31 + (x + (row % 2) * 64) / 128;
            float tint = 0.86f + Hash(brickId, 7) * 0.3f;
            float n2 = (Hash(x, y, 3) - 0.5f) * 0.10f;
            float edge = MathF.Min(1f, MathF.Min(bx - 6, by - 6) / 10f) * 0.14f + 0.86f;
            return ((0.47f * tint + n2) * edge, (0.22f * tint + n2 * 0.7f) * edge, (0.16f * tint + n2 * 0.6f) * edge);
        });

        // Wood planks
        SavePng(Path.Combine(assets, "Textures", "Wood.png"), 512, 512, (x, y) =>
        {
            int plank = x / 128;
            int px = x % 128;
            bool gap = px < 4 || (y + plank * 137) % 512 < 4;
            float grain = MathF.Sin((y * 0.11f + MathF.Sin(x * 0.045f + plank) * 3.2f + Hash(plank, y / 64) * 4f)) * 0.5f + 0.5f;
            float fine = Hash(x / 2, y, plank) * 0.10f;
            float t = (0.62f + 0.22f * grain + fine) * (0.9f + Hash(plank, 3) * 0.22f);
            float r = 0.56f * t, g = 0.37f * t, b = 0.21f * t;
            if (gap) { r *= 0.35f; g *= 0.35f; b *= 0.35f; }
            return (r, g, b);
        });

        // Subtle brushed metal / panel
        SavePng(Path.Combine(assets, "Textures", "MetalPanels.png"), 512, 512, (x, y) =>
        {
            int px = x % 128, py = y % 128;
            bool seam = px < 3 || py < 3;
            float streak = Hash(x / 64, y, 5) * 0.06f + MathF.Sin(y * 0.9f + x * 0.03f) * 0.015f;
            float rivet = (MathF.Pow(px - 16, 2) + MathF.Pow(py - 16, 2) < 12) || (MathF.Pow(px - 112, 2) + MathF.Pow(py - 16, 2) < 12) ? -0.2f : 0f;
            float v = 0.58f + streak + rivet;
            if (seam) v *= 0.45f;
            return (v, v * 1.01f, v * 1.04f);
        });
    }

    // ---------------------------------------------------------------- models
    static void WriteAsset(string fullPath, string content)
    {
        File.WriteAllText(fullPath, content);
        EnsureMeta(fullPath);
    }

    static void CreateModels(string assets)
    {
        WriteAsset(Path.Combine(assets, "Models", "Cube.obj"), MeshData.CreateCube(1f).ToObj());
        WriteAsset(Path.Combine(assets, "Models", "Sphere.obj"), MeshData.CreateSphere(0.5f, 48, 24).ToObj());
        WriteAsset(Path.Combine(assets, "Models", "Torus.obj"), MeshData.CreateTorus(0.5f, 0.2f, 56, 28).ToObj());
        WriteAsset(Path.Combine(assets, "Models", "Plane.obj"), MeshData.CreatePlane(1f, 1f).ToObj());
        WriteAsset(Path.Combine(assets, "Models", "Cylinder.obj"), MeshData.CreateCylinder(0.5f, 1f, 40).ToObj());
    }

    // ---------------------------------------------------------------- materials
    static string GuidOf(string assets, string relFromAssets)
    {
        string meta = Path.Combine(assets, relFromAssets + ".meta");
        if (!File.Exists(meta)) return "";
        try { return (string)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(meta))["guid"] ?? ""; } catch { return ""; }
    }

    static void EnsureMeta(string fullPath)
    {
        string meta = fullPath + ".meta";
        if (File.Exists(meta)) return;
        var o = new System.Text.Json.Nodes.JsonObject { ["guid"] = Guid.NewGuid().ToString("N"), ["importer"] = Path.GetExtension(fullPath).ToLowerInvariant() + "Importer" };
        File.WriteAllText(meta, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    static void CreateMaterials(string assets)
    {
        EnsureMeta(Path.Combine(assets, "Textures", "Checker.png"));
        EnsureMeta(Path.Combine(assets, "Textures", "Bricks.png"));
        EnsureMeta(Path.Combine(assets, "Textures", "Wood.png"));
        EnsureMeta(Path.Combine(assets, "Textures", "MetalPanels.png"));
        string checker = GuidOf(assets, "Textures/Checker.png");
        string bricks = GuidOf(assets, "Textures/Bricks.png");
        string wood = GuidOf(assets, "Textures/Wood.png");
        string metal = GuidOf(assets, "Textures/MetalPanels.png");

        void Mat(string name, Action<MaterialData> cfg)
        {
            var m = new MaterialData { Name = name };
            cfg(m);
            WriteAsset(Path.Combine(assets, "Materials", name + ".mat"), m.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        Mat("Ground Tiles", m => { m.AlbedoMap = checker; m.AlbedoColor = new Color(0.82f, 0.84f, 0.88f); m.Tiling = new Vector2(14, 14); m.Smoothness = 0.42f; m.Metallic = 0.0f; });
        Mat("Brick Stone", m => { m.AlbedoMap = bricks; m.Tiling = new Vector2(2, 2); m.Smoothness = 0.18f; });
        Mat("Wood Planks", m => { m.AlbedoMap = wood; m.Tiling = new Vector2(2, 2); m.Smoothness = 0.38f; });
        Mat("Metal Panels", m => { m.AlbedoMap = metal; m.Tiling = new Vector2(2, 2); m.Metallic = 0.85f; m.Smoothness = 0.62f; });
        Mat("Red Paint", m => { m.AlbedoColor = new Color(0.74f, 0.10f, 0.08f); m.Smoothness = 0.82f; m.Metallic = 0.05f; });
        Mat("Gold", m => { m.AlbedoColor = new Color(1.0f, 0.76f, 0.33f); m.Smoothness = 0.86f; m.Metallic = 1.0f; });
        Mat("Chrome", m => { m.AlbedoColor = new Color(0.93f, 0.94f, 0.96f); m.Smoothness = 0.95f; m.Metallic = 1.0f; });
        Mat("Copper", m => { m.AlbedoColor = new Color(0.95f, 0.53f, 0.36f); m.Smoothness = 0.74f; m.Metallic = 1.0f; });
        Mat("Matte Blue", m => { m.AlbedoColor = new Color(0.10f, 0.27f, 0.62f); m.Smoothness = 0.22f; m.Metallic = 0.0f; });
        Mat("Green Plastic", m => { m.AlbedoColor = new Color(0.13f, 0.60f, 0.33f); m.Smoothness = 0.80f; m.Metallic = 0.0f; });
        Mat("Checker Ball", m => { m.AlbedoMap = checker; m.Tiling = new Vector2(3, 2); m.Smoothness = 0.70f; });
        Mat("Glass", m => { m.AlbedoColor = new Color(0.62f, 0.84f, 0.95f, 0.32f); m.Smoothness = 0.96f; m.Metallic = 0.0f; });
        Mat("Emissive Amber", m => { m.AlbedoColor = new Color(0.12f, 0.08f, 0.03f); m.EmissionColor = new Color(1.0f, 0.55f, 0.15f); m.EmissionIntensity = 7.5f; m.Smoothness = 0.6f; });
    }

    // ---------------------------------------------------------------- animations
    static void CreateAnimations(string assets)
    {
        // Hero: spin + vertical bob
        var hero = new AnimationClipData { Name = "HeroMotion", Loop = true };
        var spin = hero.GetOrAddBinding("", AnimatedProperty.LocalEulerY);
        spin.Curve.Keys.Add(new Keyframe(0, 0, 60, 60, KeyInterpolation.Linear));
        spin.Curve.Keys.Add(new Keyframe(8, 360, 60, 60, KeyInterpolation.Linear));
        var bob = hero.GetOrAddBinding("", AnimatedProperty.LocalPositionY);
        bob.Curve.Keys.Add(new Keyframe(0, 1.95f));
        bob.Curve.Keys.Add(new Keyframe(2, 2.35f));
        bob.Curve.Keys.Add(new Keyframe(4, 1.95f));
        bob.Curve.Keys.Add(new Keyframe(6, 2.35f));
        bob.Curve.Keys.Add(new Keyframe(8, 1.95f));
        bob.Curve.SmoothTangents();
        WriteAsset(Path.Combine(assets, "Animations", "HeroMotion.anim"), hero.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        // Spinner cubes: rotate around Y, 4s loop
        var spinClip = new AnimationClipData { Name = "Spin", Loop = true };
        var s = spinClip.GetOrAddBinding("", AnimatedProperty.LocalEulerY);
        s.Curve.Keys.Add(new Keyframe(0, 0, 90, 90, KeyInterpolation.Linear));
        s.Curve.Keys.Add(new Keyframe(4, 360, 90, 90, KeyInterpolation.Linear));
        WriteAsset(Path.Combine(assets, "Animations", "Spin.anim"), spinClip.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        // Hover cube: position + slight tilt
        var hover = new AnimationClipData { Name = "HoverTilt", Loop = true };
        var hy = hover.GetOrAddBinding("", AnimatedProperty.LocalPositionY);
        hy.Curve.Keys.Add(new Keyframe(0, 0.75f)); hy.Curve.Keys.Add(new Keyframe(1.5f, 1.35f)); hy.Curve.Keys.Add(new Keyframe(3f, 0.75f));
        hy.Curve.SmoothTangents();
        var tz = hover.GetOrAddBinding("", AnimatedProperty.LocalEulerZ);
        tz.Curve.Keys.Add(new Keyframe(0, -12f)); tz.Curve.Keys.Add(new Keyframe(1.5f, 12f)); tz.Curve.Keys.Add(new Keyframe(3f, -12f));
        tz.Curve.SmoothTangents();
        WriteAsset(Path.Combine(assets, "Animations", "HoverTilt.anim"), hover.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    // ---------------------------------------------------------------- scene
    static void CreateScene(string assets)
    {
        string G(string rel) => GuidOf(assets, rel);
        string cube = G("Models/Cube.obj"), sphere = G("Models/Sphere.obj"), torus = G("Models/Torus.obj"), plane = G("Models/Plane.obj"), cylinder = G("Models/Cylinder.obj");
        string mGround = G("Materials/Ground Tiles.mat"), mBrick = G("Materials/Brick Stone.mat"), mWood = G("Materials/Wood Planks.mat"), mMetal = G("Materials/Metal Panels.mat"),
            mRed = G("Materials/Red Paint.mat"), mGold = G("Materials/Gold.mat"), mChrome = G("Materials/Chrome.mat"), mCopper = G("Materials/Copper.mat"),
            mBlue = G("Materials/Matte Blue.mat"), mGreen = G("Materials/Green Plastic.mat"), mChecker = G("Materials/Checker Ball.mat"), mGlass = G("Materials/Glass.mat"), mGlow = G("Materials/Emissive Amber.mat");
        string aHero = G("Animations/HeroMotion.anim"), aSpin = G("Animations/Spin.anim"), aHover = G("Animations/HoverTilt.anim");

        var scene = new Scene { Name = "SampleScene" };
        scene.SuppressChanged = true;

        GameObject Go(string name, Transform parent, Vector3 pos, Vector3 euler, Vector3? scale = null)
        {
            var go = scene.CreateGameObject(name, parent);
            go.Transform.LocalPosition = pos;
            go.Transform.LocalRotation = Quaternion.Euler(euler);
            if (scale.HasValue) go.Transform.LocalScale = scale.Value;
            return go;
        }
        void Mesh(GameObject go, string meshGuid, string matGuid, bool shadows = true)
        {
            go.AddComponent(new MeshFilter { MeshGuid = meshGuid });
            go.AddComponent(new MeshRenderer { MaterialGuid = matGuid, CastShadows = shadows });
        }

        // ---- environment
        var env = Go("Environment", null, Vector3.zero, Vector3.zero);
        var ground = Go("Ground", env.Transform, new Vector3(0, 0, 2), new Vector3(0, 0, 0), new Vector3(34, 1, 34));
        Mesh(ground, plane, mGround, false);
        ground.AddComponent(new BoxCollider { Center = new Vector3(0, -0.5f, 0), Size = Vector3.one });
        // back wall & side ledge (architecture to catch light and shadows)
        var wall = Go("Back Wall", env.Transform, new Vector3(0, 2.6f, 7.2f), new Vector3(0, 0, 0), new Vector3(26, 5.2f, 0.5f));
        Mesh(wall, cube, mBrick);
        var ledge = Go("Left Ledge", env.Transform, new Vector3(-7.6f, 0.35f, 1.5f), new Vector3(0, 0, 0), new Vector3(2.2f, 0.7f, 12));
        Mesh(ledge, cube, mMetal);
        var step = Go("Step Cube", env.Transform, new Vector3(6.9f, 0.25f, 0.6f), new Vector3(0, 12, 0), new Vector3(1.8f, 0.5f, 1.8f));
        Mesh(step, cube, mWood);
        var crate = Go("Crate", env.Transform, new Vector3(7.0f, 0.95f, 0.4f), new Vector3(0, -18, 0), new Vector3(1.0f, 1.0f, 1.0f));
        Mesh(crate, cube, mWood);
        // pillars
        var pillarL = Go("Pillar Left", env.Transform, new Vector3(-8.4f, 2.2f, -1.2f), Vector3.zero, new Vector3(0.9f, 4.4f, 0.9f));
        Mesh(pillarL, cylinder, mBrick);
        var pillarR = Go("Pillar Right", env.Transform, new Vector3(8.4f, 2.2f, -1.2f), Vector3.zero, new Vector3(0.9f, 4.4f, 0.9f));
        Mesh(pillarR, cylinder, mBrick);

        // ---- material spheres row
        var row = Go("Material Showcase", null, Vector3.zero, Vector3.zero);
        (string name, string mat, float bobPhase)[] balls =
        {
            ("Ball Red Paint", mRed, 0), ("Ball Gold", mGold, 1), ("Ball Chrome", mChrome, 2), ("Ball Copper", mCopper, 3),
            ("Ball Matte Blue", mBlue, 4), ("Ball Green Plastic", mGreen, 5), ("Ball Checkered", mChecker, 6),
        };
        for (int i = 0; i < balls.Length; i++)
        {
            var b = Go(balls[i].name, row.Transform, new Vector3(-4.8f + i * 1.6f, 0.55f, -1.0f), Vector3.zero, new Vector3(1.1f, 1.1f, 1.1f));
            Mesh(b, sphere, balls[i].mat);
            b.AddComponent(new SphereCollider { Radius = 0.5f });
        }

        // ---- hero torus (animated)
        var hero = Go("Hero Torus", null, new Vector3(0f, 1.95f, 1.8f), new Vector3(18, 0, 0), new Vector3(2.3f, 2.3f, 2.3f));
        Mesh(hero, torus, mCopper);
        hero.AddComponent(new Animator { ClipGuid = aHero, Loop = true, Speed = 0.8f });

        // ---- floating hover cube + glass sphere
        var hover = Go("Hover Cube", null, new Vector3(-3.1f, 0.75f, 1.4f), new Vector3(0, 24, 0), new Vector3(0.85f, 0.85f, 0.85f));
        Mesh(hover, cube, mGold);
        hover.AddComponent(new Animator { ClipGuid = aHover, Loop = true, Speed = 1.0f });

        var glass = Go("Glass Sphere", null, new Vector3(3.2f, 0.62f, 0.9f), Vector3.zero, new Vector3(1.25f, 1.25f, 1.25f));
        Mesh(glass, sphere, mGlass, false);
        glass.AddComponent(new SphereCollider { Radius = 0.5f });

        // ---- glowing lanterns near the point lights
        var lamp1 = Go("Amber Lamp", null, new Vector3(-5.6f, 0.28f, -2.9f), Vector3.zero, new Vector3(0.5f, 0.5f, 0.5f));
        Mesh(lamp1, cube, mGlow, false);
        var lamp2 = Go("Cyan Lamp", null, new Vector3(5.6f, 0.28f, -2.9f), Vector3.zero, new Vector3(0.5f, 0.5f, 0.5f));
        Mesh(lamp2, cube, mGlow, false);

        // ---- physics props (drop on Play)
        var physCube = Go("Physics Crate", null, new Vector3(-1.6f, 4.6f, -2.4f), new Vector3(15, 20, 8), new Vector3(0.8f, 0.8f, 0.8f));
        Mesh(physCube, cube, mRed);
        physCube.AddComponent(new BoxCollider { Size = Vector3.one });
        physCube.AddComponent(new Rigidbody { Mass = 2f });
        var physBall = Go("Physics Ball", null, new Vector3(1.2f, 5.8f, -2.6f), Vector3.zero, new Vector3(1.0f, 1.0f, 1.0f));
        Mesh(physBall, sphere, mGreen);
        physBall.AddComponent(new SphereCollider { Radius = 0.5f });
        physBall.AddComponent(new Rigidbody { Mass = 1.5f });

        // ---- lights
        var lights = Go("Lighting", null, Vector3.zero, Vector3.zero);
        var sun = Go("Sun", lights.Transform, new Vector3(0, 7, -4), new Vector3(46, -32, 0), null);
        sun.AddComponent(new Light { Type = LightType.Directional, Color = new Color(1.0f, 0.94f, 0.84f), Intensity = 3.6f, CastShadows = true, ShadowStrength = 0.92f, ShadowNormalBias = 0.6f });
        var rim = Go("Cool Rim Light", lights.Transform, new Vector3(0, 6, 6), new Vector3(32, 152, 0), null);
        rim.AddComponent(new Light { Type = LightType.Directional, Color = new Color(0.45f, 0.62f, 1.0f), Intensity = 0.55f, CastShadows = false });
        var p1 = Go("Amber Point Light", lights.Transform, new Vector3(-5.4f, 1.3f, -2.8f), Vector3.zero, null);
        p1.AddComponent(new Light { Type = LightType.Point, Color = new Color(1.0f, 0.52f, 0.20f), Intensity = 11f, Range = 8.5f, CastShadows = false });
        var p2 = Go("Cyan Point Light", lights.Transform, new Vector3(5.4f, 1.3f, -2.8f), Vector3.zero, null);
        p2.AddComponent(new Light { Type = LightType.Point, Color = new Color(0.22f, 0.55f, 1.0f), Intensity = 11f, Range = 8.5f, CastShadows = false });
        var spot = Go("Hero Spot", lights.Transform, new Vector3(0.6f, 6.6f, -3.0f), new Vector3(56, -6, 0), null);
        spot.AddComponent(new Light { Type = LightType.Spot, Color = new Color(1.0f, 0.95f, 0.88f), Intensity = 90f, Range = 18f, SpotAngle = 54f, InnerSpotAngle = 26f, CastShadows = true });

        // ---- camera
        var camGo = Go("Main Camera", null, new Vector3(0f, 2.55f, -9.4f), Vector3.zero, null);
        Vector3 camTarget = new(0f, 1.55f, 1.2f);
        camGo.Transform.LocalRotation = Quaternion.LookRotation((camTarget - camGo.Transform.LocalPosition).normalized, Vector3.up);
        camGo.AddComponent(new Camera { FieldOfView = 46f, NearClipPlane = 0.1f, FarClipPlane = 300f, ClearSkybox = true, Exposure = 1.0f });

        scene.SuppressChanged = false;
        string json = SceneSerializer.Save(scene);
        File.WriteAllText(Path.Combine(assets, "Scenes", "SampleScene.scene"), json);
        EnsureMeta(Path.Combine(assets, "Scenes", "SampleScene.scene"));

        // project settings
        string projDir = Path.Combine(Path.GetDirectoryName(assets)!, "ProjectSettings");
        Directory.CreateDirectory(projDir);
        var ps = new System.Text.Json.Nodes.JsonObject
        {
            ["projectName"] = "Orion Sample Project",
            ["companyName"] = "DefaultCompany",
            ["defaultScene"] = "Assets/Scenes/SampleScene.scene",
            ["rendering"] = new System.Text.Json.Nodes.JsonObject { ["shadows"] = true, ["shadowResolution"] = 2048, ["ssao"] = true, ["bloom"] = true }
        };
        File.WriteAllText(Path.Combine(projDir, "ProjectSettings.json"), ps.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
