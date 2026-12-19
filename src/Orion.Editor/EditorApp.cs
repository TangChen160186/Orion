using System.Diagnostics;
using System.Text.Json.Nodes;
using Orion.Animation;
using Orion.Assets;
using Orion.Physics;
using Orion.Rendering;
using Orion.UI;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.WebGPU;
using Silk.NET.Windowing;

namespace Orion.Editor;

using Debug = Orion.Debug;
using IWindow = Silk.NET.Windowing.IWindow;

/// <summary>Orion Editor application: Unity-style dark editor shell hosting the scene renderer, asset pipeline and tools.</summary>
public sealed unsafe partial class EditorApp
{
    // ---- configuration
    public string ProjectRoot { get; private set; } = "";
    public string DefaultSceneRel = "Assets/Scenes/SampleScene.scene";
    string _capturePath; int _captureFrames = 50; int _framesRendered; bool _captureDone; bool _startGame, _startConsole, _startPlay, _selfTest, _gizmoTest, _resizeTest, _dockTest, _demoDrag, _hierTest, _inputTest, _uiTest, _renderTest, _renderGolden; int _demoHier = -1, _demoProject = -1, _demoUi = -1;
    string _startScene = "";

    // ---- window & gpu
    IWindow _window; IInputContext _input; IMouse _mouse; IKeyboard _keyboard; IntPtr _hwnd;
    public SceneRenderer Renderer { get; private set; }
    public ThumbnailRenderer Thumbs { get; private set; }
    public UIRenderer UIRenderer { get; private set; }
    public FontAtlas Fonts { get; private set; }
    public readonly UIDrawList DrawList = new();
    public readonly UIInput Input = new();

    // ---- scene & selection
    public Scene Scene { get; private set; }
    public GameObject SelectedObject { get; private set; }
    public readonly List<GameObject> Selection = new();
    public AssetEntry SelectedAsset { get; private set; }
    public GameObject AnimationTarget { get; private set; }
    public readonly HashSet<int> Collapsed = new();
    public string HierarchySearch = "";
    public readonly List<GameObject> VisibleHierarchy = new();

    // ---- panels state / docking
    public DockManager Dock = DockManager.CreateDefault();
    public string ProjectFolder = "Assets/Materials";
    public string ProjectSearch = "";
    public bool ConsoleCollapse, ConsoleAutoScroll = true;
    public int SelectedLog = -1;

    // ---- toolbar / tools
    public int Tool = 0;          // 0 Move, 1 Rotate, 2 Scale, 3 Hand
    public bool PivotCenter = true; // false = pivot
    public bool LocalSpace = false;
    public bool SceneGrid = true, SceneShadows = true, SceneSsao = true, SceneBloom = true;
    /// <summary>Scene-view component gizmos (camera / light icons + ranges, collider wireframes and edit handles).</summary>
    public bool SceneGizmos = true;
    // ---- R6: Rendering Debugger panel state
    /// <summary>Rendering Debugger view (0 off, 1 albedo, 2 normal, 3 roughness, 4 metallic, 5 AO, 6 emission, 7 lighting only).</summary>
    public int SceneDebugView = 0;
    /// <summary>Active quality tier index of the render pipeline asset (see <see cref="PipelineAssetGuid"/>).</summary>
    public int QualityLevel = 2;
    /// <summary>GUID of the RenderPipelineAsset (.renderpipeline) applied to the Scene / Game views.</summary>
    public string PipelineAssetGuid = "";

    // ---- scene camera controller (free-fly position + persistent pivot for orbit/zoom)
    public Camera SceneCam { get; private set; }
    Vector3 _camTarget = new(0f, 1.35f, 1.0f);
    Vector3 _camPos;
    float _camYaw = -7f, _camPitch = 12f, _camDist = 11.2f;
    public bool CamLooking, CamOrbitDrag, CamPanDrag, CamZoomDrag, CamHandDrag;
    bool _camInit;

    // ---- play mode
    public bool Playing { get; private set; }
    public bool Paused { get; private set; }
    public float Time { get; private set; }
    public float Fps { get; private set; }
    // pre-play snapshot so stopping Play restores the exact edit-time state (scene, selection, animation preview, active tab)
    string _prePlaySceneJson, _prePlayScenePath, _prePlayTab = "scene", _prePlayAnimClipGuid = "", _prePlayAnimTargetPath = "";
    readonly List<string> _prePlaySelection = new();
    float _prePlayAnimTime; int _prePlayAnimBinding; bool _prePlayAnimPlaying;
    double _fpsTimer; int _fpsFrames;
    readonly AnimationSystem _animSystem = new();
    PhysicsWorld _physics = new();

    // ---- render results & viewports (filled during frame)
    public RenderResult SceneResult, GameResult;
    public Rect SceneViewport, GameViewport;
    public Rect SceneToolbarRect, GameToolbarRect;

    // ---- animation editor
    public AnimationClipData AnimClip { get; private set; }
    public string AnimClipGuid { get; private set; } = "";
    public int AnimSelectedBinding = 0, AnimSelectedKey = -1;
    public float AnimTime = 0f;
    public bool AnimPlaying = false;
    public AnimatorRuntime AnimRuntime { get; private set; }
    bool _animDirty;
    // key drag state
    public bool AnimDraggingKey; public int AnimDragBinding = -1, AnimDragKey = -1;
    public float AnimDragStartTime, AnimDragStartValue, AnimDragStartMouseX, AnimDragStartMouseY;
    public int AnimDragMode; // 1 = dope (time only), 2 = curve (time+value)

    // ---- misc
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _lastTime;

    // ================================================================== entry
    public int Run(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--project" && i + 1 < args.Length) ProjectRoot = args[++i];
            else if (args[i] == "--scene" && i + 1 < args.Length) _startScene = args[++i];
            else if (args[i] == "--capture" && i + 1 < args.Length) _capturePath = args[++i];
            else if (args[i] == "--frames" && i + 1 < args.Length) _captureFrames = int.Parse(args[++i]);
            else if (args[i] == "--game") _startGame = true;
            else if (args[i] == "--console") _startConsole = true;
            else if (args[i] == "--play") _startPlay = true;
            else if (args[i] == "--selftest") _selfTest = true;
            else if (args[i] == "--gizmo-test") _gizmoTest = true;
            else if (args[i] == "--resize-test") _resizeTest = true;
            else if (args[i] == "--dock-test") _dockTest = true;
            else if (args[i] == "--demo-dock-drag") _demoDrag = true;
            else if (args[i] == "--hierarchy-test") _hierTest = true;
            else if (args[i] == "--demo-hierarchy" && i + 1 < args.Length) _demoHier = int.Parse(args[++i]);
            else if (args[i] == "--demo-project" && i + 1 < args.Length) _demoProject = int.Parse(args[++i]);
            else if (args[i] == "--input-test") _inputTest = true;
            else if (args[i] == "--ui-test") _uiTest = true;
            else if (args[i] == "--render-test") _renderTest = true;
            else if (args[i] == "--render-golden") _renderGolden = true;
            else if (args[i] == "--demo-ui" && i + 1 < args.Length) _demoUi = int.Parse(args[++i]);
            else if (args[i] == "--style-font" && i + 1 < args.Length) _demoStyleFont = int.Parse(args[++i]);
            else if (args[i] == "--style-accent" && i + 1 < args.Length) _demoStyleAccent = int.Parse(args[++i]);
        }
        if (string.IsNullOrEmpty(ProjectRoot))
        {
            string cwd = Directory.GetCurrentDirectory();
            if (Directory.Exists(Path.Combine(cwd, "Assets")) || Directory.Exists(Path.Combine(cwd, "Engine"))) ProjectRoot = cwd;
            else
            {
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Engine"))) dir = dir.Parent;
                ProjectRoot = dir?.FullName ?? cwd;
            }
        }
        ProjectRoot = Path.GetFullPath(ProjectRoot);
        Debug.Log($"Orion Editor starting, project root: {ProjectRoot}");
        SampleContent.Ensure(ProjectRoot);
        SampleContent.EnsureShaderSamples(ProjectRoot);

        var opts = WindowOptions.Default;
        opts.Size = new Vector2D<int>(1600, 900);
        opts.Title = "Orion Engine — SampleScene — PC, Mac & Linux Standalone <DX12/Vulkan>";
        opts.API = GraphicsAPI.None;
        opts.VSync = true;
        opts.FramesPerSecond = 0;
        opts.UpdatesPerSecond = 0;
        opts.WindowBorder = WindowBorder.Resizable;
        _window = Window.Create(opts);
        _window.Load += OnLoad;
        _window.Render += OnRender;
        _window.Closing += () => { try { SaveAnimClip(); SaveEditorStyle(); if (!IsAutomationRun) SaveLayout(); } catch { } };
        _window.Run();
        try { if (Renderer != null) Renderer.Dispose(); } catch { }
        return 0;
    }

    // ================================================================== init
    void OnLoad()
    {
        try
        {
            Gpu.Init(_window);
            var fb = _window.FramebufferSize;
            Gpu.ConfigureSurface((uint)Math.Max(8, fb.X), (uint)Math.Max(8, fb.Y));
            ShaderLibrary.Init(Path.Combine(ProjectRoot, "Engine", "Shaders"));
            LoadEditorStyle(); // applies the saved editor style (font size, accent / selection colours) to the UI theme

            // project settings
            string psPath = Path.Combine(ProjectRoot, "ProjectSettings", "ProjectSettings.json");
            if (File.Exists(psPath))
            {
                try
                {
                    var ps = JsonNode.Parse(File.ReadAllText(psPath)) as JsonObject;
                    DefaultSceneRel = (string)ps?["defaultScene"] ?? DefaultSceneRel;
                }
                catch { }
            }

            AssetDatabase.SetGraphicsBackend(Gpu.BackendName, Gpu.SupportsBcTextures); // texture import compression profile follows the active backend
            Thumbs = new ThumbnailRenderer(); Thumbs.Init();
            Renderer = new SceneRenderer(); Renderer.Init();
            // asset re-imports (import settings changed / source changed) drop GPU caches and UI thumbnails for that asset
            AssetDatabase.Imported += e =>
            {
                try
                {
                    Renderer?.InvalidateAsset(e.Guid);
                    InvalidateAssetThumb(e.Guid);
                    if (e.Kind == AssetKind.Animation && AnimClipGuid == e.Guid) { ReloadAnimClip(); if (AnimRuntime != null && AnimClip != null) { AnimRuntime.Clip = AnimClip; SampleAnimation(); } }
                    if (e.Kind == AssetKind.Controller && e.Guid == ControllerGuid) ReloadOpenController();
                }
                catch { }
            };
            // asset pipeline (GPU thumbnails for models/materials)
            AssetDatabase.RgbaThumbnailGenerator = entry =>
            {
                try
                {
                    if (entry.Kind == AssetKind.Model)
                    {
                        var mesh = AssetDatabase.LoadMesh(entry.Guid);
                        var clay = new MaterialData { Name = "Thumb", AlbedoColor = new Color(0.60f, 0.65f, 0.72f), Smoothness = 0.38f, Metallic = 0.1f };
                        return Thumbs.RenderMesh(mesh, clay, false);
                    }
                    if (entry.Kind == AssetKind.Material)
                        return Thumbs.RenderMaterial(AssetDatabase.LoadMaterial(entry.Guid));
                }
                catch (Exception ex) { Debug.LogWarning("Thumbnail failed: " + ex.Message); }
                return null;
            };
            AssetDatabase.Initialize(ProjectRoot);
            AssetDatabase.GenerateMissingThumbnails();
            SampleContent.EnsureRobotSample(ProjectRoot);
            EnsureProfessionalScenes();
            PipelineAssetGuid = AssetDatabase.GetGuid("Assets/Settings/Default Pipeline.renderpipeline");

            string font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "segoeui.ttf");
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "arial.ttf");
            Fonts = new FontAtlas(font, fallback);
            UIRenderer = new UIRenderer(Fonts, Gpu.SurfaceFormat);

            _input = _window.CreateInput();
            _mouse = _input.Mice.Count > 0 ? _input.Mice[0] : null;
            _keyboard = _input.Keyboards.Count > 0 ? _input.Keyboards[0] : null;
            if (_mouse != null)
            {
                _mouse.MouseMove += (m, p) => Input.SetMouse(new Vector2(p.X, p.Y));
                _mouse.MouseDown += (m, b) => Input.MouseDown(b == MouseButton.Left ? 0 : b == MouseButton.Right ? 1 : b == MouseButton.Middle ? 2 : 3);
                _mouse.MouseUp += (m, b) => Input.MouseUp(b == MouseButton.Left ? 0 : b == MouseButton.Right ? 1 : b == MouseButton.Middle ? 2 : 3);
                _mouse.Scroll += (m, w) => Input.Scroll(w.Y);
            }
            if (_keyboard != null)
            {
                _keyboard.KeyDown += (k, key, idx) => { var uk = MapKey(key); if (uk != UIKey.None) Input.KeyDown(uk); };
                _keyboard.KeyUp += (k, key, idx) => { var uk = MapKey(key); if (uk != UIKey.None) Input.KeyUp(uk); };
                _keyboard.KeyChar += (k, c) => Input.Char(c);
            }
            _hwnd = (IntPtr)_window.Native.Win32!.Value.Hwnd;
            if (_capturePath != null)
            {
                ScreenCapture.SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040); // topmost, keep size/pos hidden? just topmost
                ScreenCapture.SetForegroundWindow(_hwnd);
            }

            // scene camera (editor-only, not part of the scene)
            var camGo = new GameObject("SceneCamera");
            camGo.AddComponent(new Camera { FieldOfView = 42f, NearClipPlane = 0.08f, FarClipPlane = 500f, ClearSkybox = true });
            SceneCam = camGo.GetComponent<Camera>();
            SceneCam.IsSceneViewCamera = true;
            ResetSceneCamera(_camTarget, _camYaw, _camPitch, _camDist);
            _camInit = true;

            LoadTagsAndLayers();
            LoadScene(!string.IsNullOrEmpty(_startScene) && File.Exists(Path.Combine(ProjectRoot, _startScene)) ? _startScene : DefaultSceneRel);
            bool layoutRestored = TryLoadLayout();
            // a scene-embedded editor view hint wins over the camera restored from the previous session's layout
            if (Scene?.Lighting != null && Scene.Lighting.HasViewHint)
                ResetSceneCamera(Scene.Lighting.ViewTarget, Scene.Lighting.ViewYaw, Scene.Lighting.ViewPitch, Scene.Lighting.ViewDist);
            if (!layoutRestored)
            {
                // showcase default selection: hero object with its animation clip open in the editor
                var hero = Scene.Find("Hero Torus") ?? Scene.Roots.FirstOrDefault();
                if (hero != null)
                {
                    Select(hero);
                    OpenAnimationPanelFor(hero);
                    if (AnimClip != null)
                    {
                        AnimSelectedBinding = Mathf.Min(1, AnimClip.Bindings.Count - 1);
                        AnimTime = 2.15f; SampleAnimation();
                    }
                }
            }
            ResetUndoBaseline();
            if (_selfTest) { RunSelfTest(); _window.Close(); }
            if (_renderTest || _renderGolden) { RunRenderTest(_renderGolden); _window.Close(); }
            if (_gizmoTest) InitGizmoTest();
            if (_resizeTest) InitResizeTest();
            if (_dockTest) InitDockTest();
            if (_demoDrag) InitDockDragDemo();
            if (_hierTest) InitHierarchyTest();
            if (_demoHier >= 0) InitHierarchyDemo(_demoHier);
            if (_demoProject >= 0) InitProjectDemo(_demoProject);
            if (_inputTest) InitInputTest();
            if (_uiTest) InitUiTest();
            if (_demoUi >= 0) InitUiDemo(_demoUi);
            if (_startGame) { Dock.OpenPanel("game"); Dock.Activate("game"); }
            if (_startConsole) { Dock.OpenPanel("console"); Dock.Activate("console"); }
            if (_startPlay) StartPlay();
            Debug.Log($"Editor ready. WebGPU: {Gpu.AdapterName} ({Gpu.BackendName})");
        }
        catch (Exception ex)
        {
            Debug.LogError("Editor load failed: " + ex);
            _window.Close();
        }
    }

    static UIKey MapKey(Silk.NET.Input.Key k) => k switch
    {
        Silk.NET.Input.Key.Backspace => UIKey.Backspace,
        Silk.NET.Input.Key.Delete => UIKey.Delete,
        Silk.NET.Input.Key.Enter => UIKey.Enter,
        Silk.NET.Input.Key.Escape => UIKey.Escape,
        Silk.NET.Input.Key.Tab => UIKey.Tab,
        Silk.NET.Input.Key.Left => UIKey.Left,
        Silk.NET.Input.Key.Right => UIKey.Right,
        Silk.NET.Input.Key.Up => UIKey.Up,
        Silk.NET.Input.Key.Down => UIKey.Down,
        Silk.NET.Input.Key.Home => UIKey.Home,
        Silk.NET.Input.Key.End => UIKey.End,
        Silk.NET.Input.Key.F2 => UIKey.F2,
        Silk.NET.Input.Key.F5 => UIKey.F5,
        Silk.NET.Input.Key.A => UIKey.A,
        Silk.NET.Input.Key.C => UIKey.C,
        Silk.NET.Input.Key.V => UIKey.V,
        Silk.NET.Input.Key.Z => UIKey.Z,
        Silk.NET.Input.Key.X => UIKey.X,
        Silk.NET.Input.Key.D => UIKey.D,
        Silk.NET.Input.Key.S => UIKey.S,
        Silk.NET.Input.Key.F => UIKey.F,
        Silk.NET.Input.Key.Y => UIKey.Y,
        _ => UIKey.None
    };

    void UpdateModifiers()
    {
        if (_keyboard == null) return;
        Input.Ctrl = _keyboard.IsKeyPressed(Silk.NET.Input.Key.ControlLeft) || _keyboard.IsKeyPressed(Silk.NET.Input.Key.ControlRight) || TestHoldCtrl;
        Input.Shift = _keyboard.IsKeyPressed(Silk.NET.Input.Key.ShiftLeft) || _keyboard.IsKeyPressed(Silk.NET.Input.Key.ShiftRight) || TestHoldShift;
        Input.Alt = _keyboard.IsKeyPressed(Silk.NET.Input.Key.AltLeft) || _keyboard.IsKeyPressed(Silk.NET.Input.Key.AltRight) || TestHoldAlt;
    }

    public bool TestHoldAlt;

    // ================================================================== scene management
    public void LoadScene(string relPath)
    {
        string full = AssetDatabase.FullFromRel(relPath);
        Scene scene;
        if (File.Exists(full))
        {
            scene = SceneSerializer.Load(File.ReadAllText(full), relPath);
            scene.Name = Path.GetFileNameWithoutExtension(relPath);
        }
        else
        {
            scene = new Scene { Name = Path.GetFileNameWithoutExtension(relPath) };
            scene.FilePath = relPath;
        }
        AssignScene(scene);
        var vl = scene.Lighting;
        if (vl != null && vl.HasViewHint) ResetSceneCamera(vl.ViewTarget, vl.ViewYaw, vl.ViewPitch, vl.ViewDist);
        Undo.Clear();
        ResetUndoBaseline();
    }

    void AssignScene(Scene scene)
    {
        Scene = scene;
        SelectedObject = null; SelectedAsset = null; AnimationTarget = null;
        Selection.Clear(); RenamingObject = null; HierDragCand = null; HierDragGo = null; HierDragActive = false;
        _hierAnchor = null; HierarchyRevealPending = false;
        AnimRuntime = null; AnimClip = null; AnimClipGuid = "";
        ResetControllerEditorState();
        _animSystem.Reset();
        Collapsed.Clear();
        VisibleHierarchy.Clear();
        SelectedLog = -1;
        ComponentGizmos.Cancel();
    }

    public void SaveScene()
    {
        if (Scene == null) return;
        string rel = Scene.FilePath ?? DefaultSceneRel;
        Scene.FilePath = rel;
        string full = AssetDatabase.FullFromRel(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full));
        File.WriteAllText(full, SceneSerializer.Save(Scene));
        Debug.Log($"Saved scene: {rel}");
        AssetDatabase.Refresh();
    }

    public void RefreshAssets()
    {
        AssetDatabase.Refresh();
        AssetDatabase.GenerateMissingThumbnails();
        // entries are re-created by a refresh: re-resolve stored references by GUID
        if (ProjectSelected != null) ProjectSelected = AssetDatabase.GetEntry(ProjectSelected.Guid) ?? ProjectSelected;
        if (PingEntry != null) PingEntry = AssetDatabase.GetEntry(PingEntry.Guid);
        if (SelectedAsset != null) SelectedAsset = AssetDatabase.GetEntry(SelectedAsset.Guid);
        if (AnimClipGuid != "") ReloadAnimClip();
        Debug.Log("AssetDatabase refreshed (" + AssetDatabase.Entries.Count + " assets)");
    }

    // ================================================================== selection
    public void Select(GameObject go)
    {
        Selection.Clear();
        if (go != null) { Selection.Add(go); ExpandAncestors(go); }
        SelectedObject = go;
        SelectedAsset = null;
        _hierAnchor = go;
        HierarchyRevealPending = go != null;
    }

    /// <summary>Opens an asset in the Inspector (same as double-clicking it in the Project panel).</summary>
    public void SelectAsset(AssetEntry e) => OpenAssetInspector(e);

    public void Deselect()
    {
        CommitRename();
        SelectedObject = null; SelectedAsset = null; Selection.Clear(); RenamingObject = null; _hierAnchor = null;
    }

    public void FrameSelected()
    {
        if (SelectedObject == null) return;
        Vector3 c = SelectedObject.Transform.Position;
        float radius = 1.2f;
        var mf = SelectedObject.GetComponent<MeshFilter>();
        var mesh = mf != null && mf.Enabled ? AssetDatabase.LoadMesh(mf.MeshGuid) : null;
        if (mesh == null)
        {
            var smr = SelectedObject.GetComponent<SkinnedMeshRenderer>();
            if (smr != null) mesh = AssetDatabase.LoadModel(smr.ModelGuid)?.Mesh;
        }
        if (mesh != null)
        {
            c = SelectedObject.Transform.LocalToWorldMatrix.MultiplyPoint3x4(mesh.Bounds.center);
            Vector3 sc = SelectedObject.Transform.LossyScale;
            radius = mesh.Bounds.extents.magnitude * MathF.Max(MathF.Abs(sc.x), MathF.Max(MathF.Abs(sc.y), MathF.Abs(sc.z)));
        }
        _camTarget = c;
        _camDist = Mathf.Clamp(radius * 2.6f + 0.8f, 1.4f, 60f);
        _camPos = _camTarget - SceneCamRotation * Vector3.forward * _camDist;
    }

    public void ResetLayout()
    {
        Dock.ResetDefault();
        _maximizedCheck();
    }
    void _maximizedCheck() { }

    public void AddGameObject(GameObject go)
    {
        Scene.RegisterRoot(go);
        Scene.MarkChanged();
        Select(go);
    }

    public string GuidOf(string name) => AssetDatabase.Entries.FirstOrDefault(e => e.Name == name)?.Guid ?? "";

    public GameObject CreatePrimitive(string meshName, string materialName, string name)
    {
        SetUndoLabel("Create " + name);
        var go = Scene.CreateGameObject(name);
        go.AddComponent(new MeshFilter { MeshGuid = GuidOf(meshName) });
        go.AddComponent(new MeshRenderer { MaterialGuid = GuidOf(materialName) });
        go.Transform.LocalPosition = _camTarget + SceneCam.Transform.Forward * MathF.Min(_camDist * 0.45f, 4f);
        Select(go);
        return go;
    }

    // ================================================================== play mode
    public void TogglePlay() { if (Playing) StopPlay(); else StartPlay(); }

    public void StartPlay()
    {
        if (Playing) return;
        SaveAnimClip();
        // Snapshot the edit-time state. The live scene is mutated in place by physics / animation while playing,
        // so the snapshot has to be a real serialized copy (not just the scene reference).
        _prePlaySceneJson = SceneSerializer.Save(Scene);
        _prePlayScenePath = Scene.FilePath;
        _prePlaySelection.Clear();
        foreach (var g in Selection) if (g != null && !g.IsDestroyed) _prePlaySelection.Add(g.Transform.GetPath());
        if (_prePlaySelection.Count == 0 && SelectedObject != null && !SelectedObject.IsDestroyed) _prePlaySelection.Add(SelectedObject.Transform.GetPath());
        _prePlayAnimClipGuid = AnimClipGuid ?? "";
        _prePlayAnimTargetPath = AnimationTarget != null ? AnimationTarget.Transform.GetPath() : "";
        _prePlayAnimTime = AnimTime; _prePlayAnimBinding = AnimSelectedBinding; _prePlayAnimPlaying = AnimPlaying;
        _prePlayTab = Dock.ActiveTabInStackWith("scene") ?? "scene";
        _animSystem.Reset();
        Playing = true; Paused = false;
        // Unity behaviour: pressing Play brings the Game view to the front (opens the panel when it was closed)
        Dock.OpenPanel("game");
        Dock.Activate("game");
        try { _physics.Build(Scene); } catch (Exception ex) { Debug.LogError("Physics build failed: " + ex.Message); }
        Debug.Log("Entered Play Mode");
    }

    public void StopPlay()
    {
        if (!Playing) return;
        Playing = false; Paused = false;
        _physics.Dispose();
        _animSystem.Reset();
        if (!string.IsNullOrEmpty(_prePlaySceneJson))
        {
            // restore the pre-play scene snapshot
            var ns = SceneSerializer.Load(_prePlaySceneJson, _prePlayScenePath);
            AssignScene(ns);
            var restored = new List<GameObject>();
            foreach (var p in _prePlaySelection) { var g = ns.Find(p); if (g != null && !restored.Contains(g)) restored.Add(g); }
            if (restored.Count > 0) SelectMany(restored, restored[^1]);
            // restore the animation editor preview (clip / target / playhead)
            if (!string.IsNullOrEmpty(_prePlayAnimClipGuid) && AssetDatabase.GetEntry(_prePlayAnimClipGuid) != null)
            {
                GameObject tgt = string.IsNullOrEmpty(_prePlayAnimTargetPath) ? null : ns.Find(_prePlayAnimTargetPath);
                SetAnimClip(_prePlayAnimClipGuid, tgt);
                if (AnimClip != null)
                {
                    AnimSelectedBinding = Mathf.Clamp(_prePlayAnimBinding, 0, Math.Max(0, AnimClip.Bindings.Count - 1));
                    AnimTime = Mathf.Clamp(_prePlayAnimTime, 0, AnimClip.Length);
                    AnimPlaying = _prePlayAnimPlaying;
                    SampleAnimation();
                }
            }
            _prePlaySceneJson = null;
        }
        // return to the tab that was in front before Play (e.g. Scene)
        string back = !string.IsNullOrEmpty(_prePlayTab) && Dock.ContainsPanel(_prePlayTab) ? _prePlayTab : (Dock.ContainsPanel("scene") ? "scene" : null);
        if (back != null) Dock.Activate(back);
        Undo.Clear();
        ResetUndoBaseline();
        Debug.Log("Exited Play Mode");
    }

    public void TogglePause() { if (Playing) Paused = !Paused; }

    public void StepPlay()
    {
        if (!Playing) { StartPlay(); Paused = true; }
        StepSimulation(1f / 60f);
    }

    void StepSimulation(float dt)
    {
        Scene.Update(dt);
        _animSystem.Update(Scene, dt, true);
        _physics.Step(dt, Scene);
    }

    // ================================================================== animation editor
    public void SetAnimClip(string guid, GameObject target = null)
    {
        SaveAnimClip();
        AnimClipGuid = guid ?? "";
        AnimClip = guid != null ? AssetDatabase.LoadClip(guid) : null;
        _animBaselineJson = AnimClip != null ? ClipJson(AnimClip) : "";
        AnimSelectedBinding = 0; AnimSelectedKey = -1; AnimTime = 0f; AnimPlaying = false; _animDirty = false;
        ResumeAnimPreview();
        if (AnimClip != null)
        {
            // imported skeletal clips bind to an instantiated skinned model (prefer an Animator already playing this clip)
            if (AnimClip.HasSkeletonTracks && (target == null || target.GetComponent<SkinnedMeshRenderer>() == null))
            {
                GameObject found = null;
                foreach (var a in Scene.FindComponents<Animator>())
                    if (a.ClipGuid == guid && a.GameObject.GetComponent<SkinnedMeshRenderer>() != null && a.GameObject.ActiveInHierarchy) { found = a.GameObject; break; }
                if (found == null)
                {
                    var smr = Scene.FindComponentOfType<SkinnedMeshRenderer>();
                    if (smr != null) found = smr.GameObject;
                }
                if (found != null) target = found;
            }
            if (target == null && SelectedObject != null && SelectedObject.GetComponent<Animator>() != null) target = SelectedObject;
            if (target == null)
            {
                foreach (var a in Scene.FindComponents<Animator>()) if (a.ClipGuid == guid && a.GameObject.ActiveInHierarchy) { target = a.GameObject; break; }
            }
            if (target != null)
            {
                var anim = target.GetComponent<Animator>();
                if (anim == null) anim = target.AddComponent<Animator>();
                anim.ClipGuid = guid;
                AnimationTarget = target;
                // reset the skeleton to its bind pose so bones missing from the clip do not keep poses from the previous clip
                var smr = target.GetComponent<SkinnedMeshRenderer>();
                if (smr != null && AnimClip.HasSkeletonTracks)
                {
                    var model = AssetDatabase.LoadModel(smr.ModelGuid);
                    if (model != null) ModelInstance.ResetSkeleton(target, model);
                }
                AnimRuntime = _animSystem.GetRuntime(anim);
                AnimRuntime.Clip = AnimClip;
                AnimRuntime.Playing = false;
                SampleAnimation();
            }
            else AnimationTarget = null;
        }
    }

    /// <summary>Instantiates an imported glTF model asset into the current scene in front of the camera (with its default clip).</summary>
    public GameObject InstantiateModelAsset(AssetEntry e, Vector3? position = null)
    {
        if (e == null || e.Kind != AssetKind.Model) return null;
        var model = AssetDatabase.LoadModel(e.Guid);
        if (model == null) return null;
        SetUndoLabel("Create " + e.Name);
        string clip = ModelInstance.PreferredClipGuid(e.Guid, "Idle");
        float scale = ModelInstance.DefaultUniformScale(model);
        Vector3 pos = position ?? new Vector3(_camTarget.x, 0f, _camTarget.z + 1.2f);
        var go = ModelInstance.Instantiate(Scene, e.Guid, clip, pos, Quaternion.Euler(0, 180, 0), scale, e.Name);
        if (go != null) { Scene.MarkChanged(); Select(go); }
        return go;
    }

    void ReloadAnimClip()
    {
        if (string.IsNullOrEmpty(AnimClipGuid)) return;
        AnimClip = AssetDatabase.LoadClip(AnimClipGuid);
        if (AnimRuntime != null) AnimRuntime.Clip = AnimClip;
        _animBaselineJson = AnimClip != null ? ClipJson(AnimClip) : "";
        AnimSelectedKey = -1;
    }

    public void SaveAnimClip()
    {
        if (!_animDirty || AnimClip == null || string.IsNullOrEmpty(AnimClipGuid)) return;
        string after = ClipJson(AnimClip);
        AssetDatabase.SaveClip(AnimClipGuid, AnimClip);
        if (!string.IsNullOrEmpty(_animBaselineJson) && _animBaselineJson != after)
        {
            PushAssetUndo(UndoKind.Animation, AnimClipGuid, _animBaselineJson, after, "Edit Animation");
            _animBaselineJson = after;
        }
        else _animBaselineJson = after;
        _animDirty = false;
    }

    public void MarkAnimDirty() => _animDirty = true;

    public void SampleAnimation()
    {
        if (AnimClip == null) return;
        if (AnimRuntime != null)
        {
            AnimRuntime.Time = AnimTime;
            AnimRuntime.Sample(AnimTime);
        }
    }

    public void OpenAnimationPanelFor(GameObject go)
    {
        if (go == null) return;
        var anim = go.GetComponent<Animator>();
        if (anim != null && !string.IsNullOrEmpty(anim.ClipGuid)) SetAnimClip(anim.ClipGuid, go);
    }

    public void OpenAnimationPanelFor(AssetEntry clipAsset, GameObject target = null)
    {
        if (clipAsset == null || clipAsset.Kind != AssetKind.Animation) return;
        SetAnimClip(clipAsset.Guid, target ?? SelectedObject);
    }

    /// <summary>Opens an animation clip (e.g. a skeletal clip extracted from a glTF model) in the Animation panel.</summary>
    public void OpenSkeletalClip(AssetEntry clipAsset)
    {
        if (clipAsset == null || clipAsset.Kind != AssetKind.Animation) return;
        OpenAnimationPanelFor(clipAsset, SelectedObject);
        Dock.OpenPanel("animation");
        Dock.Activate("animation");
    }

    // ================================================================== thumbnails for UI
    readonly Dictionary<string, (int id, GpuTexture tex)> _uiTex = new();
    readonly List<GpuTexture> _uiTexOwned = new();

    public int GetThumbTextureId(AssetEntry e)
    {
        if (e == null || e.IsFolder) return -1;
        if (_uiTex.TryGetValue(e.Guid, out var cached)) return cached.id;
        string path = AssetDatabase.ThumbnailPath(e.Guid);
        if (!File.Exists(path)) return -1;
        try
        {
            var (w, h, rgba) = PngCodec.Decode(File.ReadAllBytes(path));
            var tex = new GpuTexture(w, h, TextureFormat.Rgba8UnormSrgb, TextureUsage.TextureBinding | TextureUsage.CopyDst, "Thumb:" + e.Name);
            tex.Upload(rgba);
            _uiTexOwned.Add(tex);
            int id = UIRenderer.SetTexture("thumb:" + e.Guid, tex.View);
            _uiTex[e.Guid] = (id, tex);
            return id;
        }
        catch { return -1; }
    }

    int _sceneTexId = -1, _gameTexId = -1;

    readonly List<(GpuTexture tex, string key, int gen)> _deferredThumbDispose = new();

    /// <summary>Drops the cached UI thumbnail texture of an asset (after its re-import). The old GPU texture is released after this
    /// frame's UI has been rendered, because the frame may already contain draw batches that reference it. Panels drawn later in
    /// the same frame may already have created a fresh thumbnail for the asset: then the UI texture slot has been re-bound and must
    /// NOT be forgotten (the generation check in ForgetTexture keeps the new bind group alive).</summary>
    void InvalidateAssetThumb(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return;
        if (_uiTex.TryGetValue(guid, out var cached))
        {
            _uiTex.Remove(guid);
            _uiTexOwned.Remove(cached.tex);
            string key = "thumb:" + guid;
            _deferredThumbDispose.Add((cached.tex, key, UIRenderer.TextureGeneration(key)));
        }
    }

    // ================================================================== frame
    void OnRender(double delta)
    {
        try
        {
            RenderFrame(delta);
        }
        catch (Exception ex)
        {
            Debug.LogError("Frame error: " + ex);
        }
    }

    void RenderFrame(double delta)
    {
        double now = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Min(0.1, Math.Max(0.0001, now - _lastTime));
        _lastTime = now;
        Time += dt;
        _fpsFrames++; _fpsTimer += dt;
        if (_fpsTimer >= 0.5) { Fps = (float)(_fpsFrames / _fpsTimer); _fpsFrames = 0; _fpsTimer = 0; }


        var fb = _window.FramebufferSize;
        int w = Math.Max(64, fb.X), h = Math.Max(64, fb.Y);
        if (_lastW != w || _lastH != h) { _lastW = w; _lastH = h; Gpu.ConfigureSurface((uint)w, (uint)h); }

        // input frame
        UpdateModifiers();
        Input.BeginFrame(now);
        if (_gizmoScript != null) _gizmoScript(_framesRendered);
        if (!Gui.IsEditing && _keyboard != null)
        {
            bool zDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.Z);
            bool yDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.Y);
            if (Input.Ctrl && zDown && !_prevZ)
            {
                if (Input.Shift) RedoAction(); else UndoAction();
            }
            if (Input.Ctrl && yDown && !_prevY) RedoAction();
            _prevZ = zDown; _prevY = yDown;
            bool sDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.S);
            bool pDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.P);
            bool delDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.Delete);
            bool dDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.D);
            bool fDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.F);
            bool cDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.C);
            bool vDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.V);
            bool commaDown = _keyboard.IsKeyPressed(Silk.NET.Input.Key.Comma);
            // When the pointer is over the Shader Graph editor its own shortcuts (Ctrl+C/X/V/D/S/A, Del, F) own the keyboard.
            if (!ShaderGraphFocused)
            {
                if (fDown && !_prevF && SelectedObject != null && SceneViewport.Contains(Input.MousePos)) FrameSelected();
                if (Input.Ctrl && cDown && !_prevC && SelectedObject != null) CopySelected();
                if (Input.Ctrl && vDown && !_prevV) PasteIntoSelection();
                if (Input.KeyPressed(UIKey.F2) && SelectedObject != null && !Playing) StartRename(SelectedObject);
                if (Input.Ctrl && sDown && !_prevS) SaveScene();
                if (Input.Ctrl && pDown && !_prevP) TogglePlay();
                if (!Input.Ctrl && delDown && !_prevDel && SelectedObject != null) DeleteSelected();
                if (Input.Ctrl && dDown && !_prevD && SelectedObject != null) DuplicateSelected();
                if (Input.Ctrl && commaDown && !_prevComma) ToggleEditorStyle(); // Ctrl+,  Preferences
            }
            _prevS = sDown; _prevP = pDown; _prevDel = delDown; _prevD = dDown; _prevF = fDown; _prevC = cDown; _prevV = vDown; _prevComma = commaDown;
        }
        else { _prevS = true; _prevP = true; _prevDel = true; _prevD = true; _prevZ = true; _prevY = true; _prevF = true; _prevC = true; _prevV = true; _prevComma = true; }

        if (!Gui.IsEditing && Input.KeyPressed(UIKey.F5)) RefreshAssets();
        if (_styleDirty && !Input.LeftDown) { _styleDirty = false; SaveEditorStyle(); }
        if (GraphDirty && GraphData != null && !Input.LeftDown && !Gui.IsEditing) SaveGraphIfDirty();
        UpdateAssetDrag();
        if (!Playing && !_undoRestoring) SyncUndoNow();
        // play simulation
        if (Playing && !Paused) StepSimulation(dt);
        // animation panel playback (edit mode) — paused while the user drags the gizmo on the animated object
        if (!Playing && AnimClip != null && AnimRuntime != null && !AnimPreviewPaused)
        {
            if (AnimPlaying)
            {
                AnimTime += dt;
                if (AnimTime > AnimClip.Length) AnimTime %= AnimClip.Length;
            }
            SampleAnimation();
        }
        TickControllerPreview(dt);
        UpdateSceneCameraKeyboard(dt);
        RefreshSceneCamera(dt);

        // ---- layout (Unity-style docking)
        float menuH = 24, toolbarH = 44, statusH = 22;
        _rectMenu = new Rect(0, 0, w, menuH);
        _rectToolbar = new Rect(0, menuH, w, toolbarH);
        _rectStatus = new Rect(0, h - statusH, w, statusH);
        _rectDock = new Rect(0, menuH + toolbarH, w, Math.Max(80, h - menuH - toolbarH - statusH));
        Dock.ComputeLayout(_rectDock);

        // ---- 3D render targets (before UI), derived from the docked/floating panel rects
        SceneResult = null; GameResult = null; _sceneTexId = -1; _gameTexId = -1;
        var pipeAsset = LoadPipelineAsset();
        if (Dock.TryGetPanelContentRect("scene", out var scenePanel) && scenePanel.width > 60 && scenePanel.height > 52)
        {
            SceneViewport = Panels.SceneViewportFromPanel(scenePanel);
            var sceneSettings = new RenderSettings
            {
                ShowGrid = SceneGrid, Shadows = SceneShadows, Ssao = SceneSsao, Bloom = SceneBloom,
                ShadowResolution = 2048, Exposure = 0.94f, FogDensity = 0.0042f, AmbientStrength = 0.33f,
                SsaoIntensity = 0.95f, SsaoRadius = 0.5f, Contrast = 1.06f, Saturation = 1.08f, Vignette = 0.30f,
                VisibleLayers = SceneLayerMask(),
                EnvironmentGuid = Scene.Lighting.EnvironmentGuid, EnvironmentIntensity = Scene.Lighting.EnvironmentIntensity, EnvironmentRotation = Scene.Lighting.EnvironmentRotation,
                HeightFogDensity = Scene.Lighting.HeightFogDensity, HeightFogBaseHeight = Scene.Lighting.HeightFogBaseHeight, HeightFogFalloff = Scene.Lighting.HeightFogFalloff, TonemapMode = Scene.Lighting.TonemapMode,
                Taa = Scene.Lighting.Taa, AutoExposure = Scene.Lighting.AutoExposure, Ssr = Scene.Lighting.Ssr, SsrIntensity = Scene.Lighting.SsrIntensity, SsrMaxDistance = Scene.Lighting.SsrMaxDistance,
                LutGuid = Scene.Lighting.LutGuid, LutIntensity = Scene.Lighting.LutIntensity, PostGraphGuid = Scene.Lighting.PostGraphGuid, SkyGraphGuid = Scene.Lighting.SkyGraphGuid,
                SelectionObject = Playing ? null : SelectedObject, SelectionObjects = Playing ? null : Selection, SelectionThickness = 1.8f
            };
            if (pipeAsset != null) sceneSettings.ApplyQuality(pipeAsset.LevelAt(QualityLevel));
            sceneSettings.Taa = Scene.Lighting.Taa || sceneSettings.Taa;
            sceneSettings.AutoExposure = Scene.Lighting.AutoExposure || sceneSettings.AutoExposure;
            sceneSettings.Ssr = Scene.Lighting.Ssr || sceneSettings.Ssr;
            sceneSettings.DebugView = SceneDebugView;
            SceneResult = Renderer.RenderView(RenderViewId.SceneView, SceneCam, Scene, (int)SceneViewport.width, (int)SceneViewport.height, sceneSettings, Time);
            _sceneTexId = UIRenderer.SetTexture("sceneview", SceneResult.Final.View);
        }
        else SceneViewport = default;
        if (Dock.TryGetPanelContentRect("game", out var gamePanel) && gamePanel.width > 60 && gamePanel.height > 52)
        {
            GameViewport = Panels.SceneViewportFromPanel(gamePanel);
            var gameCam = Scene.MainCamera ?? SceneCam;
            var gameSettings = new RenderSettings
            {
                ShowGrid = false, Shadows = true, Ssao = true, Bloom = true, ShadowResolution = 1024, Exposure = 0.94f, FogDensity = 0.0042f, AmbientStrength = 0.33f, SsaoIntensity = 0.95f, SsaoRadius = 0.5f,
                EnvironmentGuid = Scene.Lighting.EnvironmentGuid, EnvironmentIntensity = Scene.Lighting.EnvironmentIntensity, EnvironmentRotation = Scene.Lighting.EnvironmentRotation,
                HeightFogDensity = Scene.Lighting.HeightFogDensity, HeightFogBaseHeight = Scene.Lighting.HeightFogBaseHeight, HeightFogFalloff = Scene.Lighting.HeightFogFalloff, TonemapMode = Scene.Lighting.TonemapMode,
                Taa = Scene.Lighting.Taa, AutoExposure = Scene.Lighting.AutoExposure, Ssr = Scene.Lighting.Ssr, SsrIntensity = Scene.Lighting.SsrIntensity, SsrMaxDistance = Scene.Lighting.SsrMaxDistance,
                LutGuid = Scene.Lighting.LutGuid, LutIntensity = Scene.Lighting.LutIntensity, PostGraphGuid = Scene.Lighting.PostGraphGuid, SkyGraphGuid = Scene.Lighting.SkyGraphGuid
            };
            if (pipeAsset != null) gameSettings.ApplyQuality(pipeAsset.LevelAt(QualityLevel));
            gameSettings.Taa = Scene.Lighting.Taa || gameSettings.Taa;
            gameSettings.AutoExposure = Scene.Lighting.AutoExposure || gameSettings.AutoExposure;
            gameSettings.Ssr = Scene.Lighting.Ssr || gameSettings.Ssr;
            gameSettings.DebugView = SceneDebugView;
            GameResult = Renderer.RenderView(RenderViewId.GameView, gameCam, Scene, (int)GameViewport.width, (int)GameViewport.height, gameSettings, Time);
            _gameTexId = UIRenderer.SetTexture("gameview", GameResult.Final.View);
        }
        else GameViewport = default;

        // ---- acquire swapchain & draw UI
        if (!Gpu.AcquireSurfaceTexture(out var surfTex, out var surfView, out var status)) { return; }
        Gui.BeginFrame(DrawList, Input, Fonts, now, w, h);
        Panels.DrawAll(this, w, h);
        Panels.DrawDragGhost(this);
        Gui.EndFrame();
        EndAssetDragFrame();
        UIRenderer.Render(DrawList, surfView, w, h, Theme.BgWindow.Linear * new Color(1, 1, 1, 1), now);
        if (_deferredThumbDispose.Count > 0)
        {
            foreach (var (tex, key, gen) in _deferredThumbDispose) { UIRenderer.ForgetTexture(key, gen); tex.Dispose(); }
            _deferredThumbDispose.Clear();
        }
        Gpu.Api.TextureViewRelease(surfView);
        Gpu.Present();
        Input.EndFrame();

        _framesRendered++;
        if (_capturePath != null && !_captureDone && _framesRendered >= _captureFrames)
        {
            _captureDone = true;
            try
            {
                bool ok = ScreenCapture.SaveWindowPng(_hwnd, _capturePath);
                Debug.Log($"Capture {(_captureDone ? "saved" : "failed")}: {_capturePath} ({ok})");
            }
            catch (Exception ex) { Debug.LogError("Capture failed: " + ex.Message); }
            _window.Close();
        }
    }
    int _lastW, _lastH;
    public bool _pressedS, _pressedP; bool _prevS, _prevP, _prevDel, _prevD, _prevZ, _prevY, _prevF, _prevC, _prevV, _prevComma;
    Action<int> _gizmoScript;

    // layout rects shared with panels
    public Rect _rectMenu, _rectToolbar, _rectStatus, _rectDock;
    public Rect AnimClipRect; // computed by panel

    // ================================================================== scene camera (free-fly + pivot orbit)
    public Quaternion SceneCamRotation => Quaternion.Euler(_camPitch, _camYaw, 0);

    public void ResetSceneCamera(Vector3 target, float yaw, float pitch, float dist)
    {
        _camYaw = yaw; _camPitch = pitch; _camDist = Mathf.Clamp(dist, 0.25f, 120f);
        _camTarget = target;
        _camPos = target - (Quaternion.Euler(_camPitch, _camYaw, 0) * Vector3.forward) * _camDist;
    }

    /// <summary>First-person look in place (RMB drag): rotates the camera without moving its position.</summary>
    public void SceneCamLook(float dx, float dy)
    {
        _camYaw += dx * 0.22f;
        _camPitch = Mathf.Clamp(_camPitch + dy * 0.2f, -88f, 88f);
        _camTarget = _camPos + SceneCamRotation * Vector3.forward * _camDist;
    }

    /// <summary>Orbit around the persistent pivot (Alt+LMB drag).</summary>
    public void SceneCamOrbit(float dx, float dy)
    {
        _camYaw += dx * 0.25f;
        _camPitch = Mathf.Clamp(_camPitch + dy * 0.22f, -88f, 88f);
        _camPos = _camTarget - SceneCamRotation * Vector3.forward * _camDist;
    }

    /// <summary>Move the camera and pivot together on the view plane (MMB drag / Hand tool drag).</summary>
    public void SceneCamPan(float dx, float dy)
    {
        var rot = SceneCamRotation;
        Vector3 d = (-(rot * Vector3.right) * dx + (rot * Vector3.up) * dy) * (_camDist * 0.0018f);
        _camPos += d; _camTarget += d;
    }

    /// <summary>Mouse wheel zoom toward the pivot.</summary>
    public void SceneCamZoom(float wheel)
    {
        if (MathF.Abs(wheel) < 1e-4f) return;
        _camDist = Mathf.Clamp(_camDist * MathF.Pow(0.88f, wheel), 0.25f, 120f);
        _camPos = _camTarget - SceneCamRotation * Vector3.forward * _camDist;
    }

    /// <summary>Alt+MMB vertical drag dolly.</summary>
    public void SceneCamDolly(float dy)
    {
        _camDist = Mathf.Clamp(_camDist * MathF.Exp(dy * 0.008f), 0.25f, 120f);
        _camPos = _camTarget - SceneCamRotation * Vector3.forward * _camDist;
    }

    void UpdateSceneCameraKeyboard(float dt)
    {
        if (_keyboard == null || Gui.IsEditing || !Input.RightDown) return;
        float f = 0, r = 0, u = 0;
        if (_keyboard.IsKeyPressed(Silk.NET.Input.Key.W)) f += 1;
        if (_keyboard.IsKeyPressed(Silk.NET.Input.Key.S)) f -= 1;
        if (_keyboard.IsKeyPressed(Silk.NET.Input.Key.D)) r += 1;
        if (_keyboard.IsKeyPressed(Silk.NET.Input.Key.A)) r -= 1;
        if (_keyboard.IsKeyPressed(Silk.NET.Input.Key.E)) u += 1;
        if (_keyboard.IsKeyPressed(Silk.NET.Input.Key.Q)) u -= 1;
        if (f == 0 && r == 0 && u == 0) return;
        var rot = SceneCamRotation;
        float speed = Mathf.Clamp(_camDist * 1.15f, 2.5f, 45f) * (Input.Shift ? 3f : 1f);
        Vector3 move = (rot * Vector3.forward) * f + (rot * Vector3.right) * r + Vector3.up * u;
        if (move.sqrMagnitude > 0)
        {
            _camPos += move.normalized * (speed * dt);
            _camTarget = _camPos + (rot * Vector3.forward) * _camDist;
        }
    }

    void RefreshSceneCamera(float dt)
    {
        if (SceneCam == null) return;
        SceneCam.Transform.LocalPosition = _camPos;
        SceneCam.Transform.LocalRotation = SceneCamRotation;
    }

    public Vector3 CamTarget => _camTarget;
    public float CamYaw { get => _camYaw; set => _camYaw = value; }
    public float CamPitch { get => _camPitch; set => _camPitch = value; }
    public float CamDist { get => _camDist; set => _camDist = Mathf.Clamp(value, 0.25f, 120f); }
    public Vector3 CamTargetSet { get => _camTarget; set { _camTarget = value; _camPos = _camTarget - SceneCamRotation * Vector3.forward * _camDist; } }
    public int SceneTextureId => _sceneTexId;
    public int GameTextureId => _gameTexId;
    public void MarkPressedS() => _pressedS = true;
    public void MarkPressedP() => _pressedP = true;
    public SceneRenderer RendererPublic => Renderer;
    public IReadOnlyList<LogEntry> Logs => Debug.Entries;

    /// <summary>Loads the active render pipeline asset (cached per GUID by AssetDatabase).</summary>
    public RenderPipelineAsset LoadPipelineAsset()
        => !string.IsNullOrEmpty(PipelineAssetGuid) ? AssetDatabase.LoadRenderPipeline(PipelineAssetGuid) : null;
}
