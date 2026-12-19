using Orion.Assets;
using Orion.UI;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    // Visual demo modes for the UX fixes (--demo-ui <n> --capture <png> --frames N):
    //   0 = professional colour picker open on Pillar Left's Tint
    //   1 = Material asset dropdown with thumbnails
    //   2 = Layers scene-visibility menu open (one layer hidden)
    //   3 = Play mode: Game panel active, physics props dropping
    //   4 = Inspector "Add Tag..." dialog
    //   5 = texture picker dropdown with thumbnails (Gold material asset)
    int _udMode = -1, _udFrame, _udFontSize = -1, _udAccentPreset = -1;
    int _demoStyleFont = -1, _demoStyleAccent = -1;

    public void InitUiDemo(int mode)
    {
        _udMode = mode; _udFrame = 0;
        _gizmoScript = UiDemoScript;
        Dock.ResetDefault();
        ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f);
        SceneCollapsed = false; Collapsed.Clear(); HierarchySearch = ""; HiddenLayers.Clear(); ProjectSearch = "";
        SceneGizmos = true;
        var pillar = Scene.Find("Pillar Left");
        if (pillar != null && mode < 22)
        {
            Select(pillar);
            pillar.GetComponent<MeshRenderer>().Tint = new Color(0.95f, 0.55f, 0.2f, 1f);
        }
        _udFontSize = _demoStyleFont; _udAccentPreset = _demoStyleAccent;
        // optional style overrides for screenshots: --style-font <px> / --style-accent <preset index>
        if (_demoStyleFont > 0) SetEditorFontSize(_demoStyleFont);
        if (_demoStyleAccent >= 0) ApplyAccentPreset(Panels.StyleAccentPreset(_demoStyleAccent));
        if (mode == 2)
        {
            var crate = Scene.Find("Crate");
            if (crate != null) { crate.Layer = 3; HiddenLayers.Add(3); }
        }
        if (mode == 4)
        {
            var hero = Scene.Find("Hero Torus");
            if (hero != null) { hero.Tag = "Respawn"; Select(hero); }
        }
        if (mode == 10 || mode == 11 || mode == 12)
        {
            // showcase the Rim Glow Shader Graph: preview it on the chrome ball (in memory only — demo runs never save the scene)
            var rimMat = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Rim Glow" && e.Kind == AssetKind.Material);
            var mr = Scene.Find("Ball Chrome")?.GetComponent<MeshRenderer>();
            if (rimMat != null && mr != null) mr.MaterialGuid = rimMat.Guid;
        }
        if (mode == 13 || mode == 14)
        {
            // imported glTF robot: 13 = dancing in the maximized Scene view, 14 = skeletal clip in the maximized Animation editor
            var robot = Scene.Find("Robot");
            if (robot != null) Select(robot);
            var clip = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Animation && e.Name == (mode == 13 ? "Dance" : "Running"));
            if (clip != null)
            {
                OpenSkeletalClip(clip);
                AnimTime = mode == 13 ? 0.92f : 0.38f;
                AnimSelectedBinding = 0;
                SampleAnimation();
            }
            if (mode == 13)
            {
                Dock.Maximize("scene");
                ResetSceneCamera(new Vector3(4.3f, 1.02f, 2.4f), -6f, 7f, 5.0f);
            }
            else
            {
                Dock.OpenPanel("animation");
                Dock.Activate("animation");
                Dock.Maximize("animation");
            }
        }
        if (mode == 15)
        {
            // imported glTF model asset inspector + the extracted skeletal clips in the Project panel
            ProjectFolder = "Assets/Models/RobotExpressive"; ProjectSearch = "";
            var me = AssetDatabase.GetEntryByPath("Assets/Models/RobotExpressive/RobotExpressive.glb");
            if (me != null) OpenAssetInspector(me);
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 16)
        {
            // dock tear-off: the Animation editor (opened with Dance) floats above the scene
            var robot = Scene.Find("Robot");
            if (robot != null) Select(robot);
            var clip = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Animation && e.Name == "Dance");
            if (clip != null)
            {
                OpenSkeletalClip(clip);
                AnimTime = 0.92f; AnimSelectedBinding = 0; SampleAnimation();
                Dock.FloatPanel("animation", new Vector2(1080, 430));
            }
            ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f);
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 17)
        {
            // Animation editor opened the normal way (double-click clip): docked in its normal place, not maximized
            var robot = Scene.Find("Robot");
            if (robot != null) Select(robot);
            var clip = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Animation && e.Name == "Dance");
            if (clip != null) { OpenSkeletalClip(clip); AnimTime = 0.92f; AnimSelectedBinding = 0; SampleAnimation(); }
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 18)
        {
            // Shader Graph editor opened from the asset: docked like other panels (first open -> bottom-right tab stack)
            var sg = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Shader && e.Extension == ".shadergraph");
            if (sg != null) { OpenShaderGraph(sg); OpenAssetInspector(sg); }
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 19)
        {
            // Animator Controller editor: sample 1D locomotion blend tree + trigger/exit-time transitions, maximized
            var ctrl = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Controller && e.Name == "RobotLocomotion")
                ?? AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Controller);
            var robot = Scene.Find("Robot");
            if (ctrl != null)
            {
                OpenAnimatorController(ctrl, robot);
                Dock.Maximize("animator");
            }
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 20)
        {
            // Animator Controller editor with the first Any State transition selected (transition + condition editor)
            var ctrl = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Controller && e.Name == "RobotLocomotion")
                ?? AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Controller);
            var robot = Scene.Find("Robot");
            if (ctrl != null)
            {
                OpenAnimatorController(ctrl, robot);
                SelectControllerTransition(0, true);
                Dock.Maximize("animator");
            }
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 21)
        {
            // Animator Controller editor opened from the asset: docked like other panels (not maximized, compact layout)
            var ctrl = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Controller && e.Name == "RobotLocomotion")
                ?? AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Controller);
            var robot = Scene.Find("Robot");
            if (ctrl != null) OpenAnimatorController(ctrl, robot);
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 22)
        {
            // zoomed-out Scene view: verifies the directional light still lights the scene beyond the shadow distance
            Deselect();
            ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 16f, 78f);
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 23)
        {
            // Camera gizmo: Main Camera selected (frustum + FOV / far-clip handles), seen from the side
            var cam = Scene.MainCamera;
            if (cam != null) Select(cam.GameObject);
            ResetSceneCamera(new Vector3(0f, 2.4f, -2.0f), 62f, 14f, 17f);
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 24)
        {
            // Spot light gizmo: Hero Spot selected (outer / inner cones + range / spot-angle / inner-angle handles)
            var spot = Scene.Find("Hero Spot");
            if (spot != null) Select(spot);
            ResetSceneCamera(new Vector3(0.3f, 3.6f, -0.6f), -7f, 16f, 12f);
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 25)
        {
            // Point light gizmo: Amber Point Light selected (range sphere + range handle)
            var pl = Scene.Find("Amber Point Light");
            if (pl != null) Select(pl);
            ResetSceneCamera(new Vector3(-3.4f, 1.5f, -1.4f), -22f, 13f, 8.5f);
            Input.SetMouse(new Vector2(8, 8));
        }
        if (mode == 27)
        {
            // PBR reference showcase scene (OrionPBR.gltf + OrionOrb.glb): full glTF PBR textures, emissive panel, studio lights
            InitRenderShowcaseDemo();
            return;
        }
        if (mode == 28)
        {
            // Shader Graph R2: "Custom Light" graph opened in the Light stage (Godot light()-style per-light function) + WGSL preview
            var sgLight = AssetDatabase.GetEntryByPath("Assets/Shaders/Custom Light.shadergraph");
            if (sgLight != null)
            {
                OpenShaderGraph(sgLight);
                Dock.Maximize("shadergraph");
                ClearGraphSelection();
                SetGraphStage(ShaderStages.Light);
                GraphShowCode = true;
                GraphNeedsFrame = true;
            }
            Input.SetMouse(new Vector2(8, 8));
            return;
        }
        if (mode == 30)
        {
            // R3 lighting studio: HDRI environment + point light cube shadows + height fog + Khronos Neutral tonemap
            InitLightingStudioDemo();
            return;
        }
        if (mode == 31)
        {
            // R4 post-processing: TAA + SSR + histogram auto exposure + film-warm 3D LUT (scene-level lighting options)
            InitPostFxDemo();
            return;
        }
        if (mode == 32)
        {
            // R5 scale showcase: automatic GPU instancing + depth prepass + Hi-Z occlusion culling + indirect draws
            InitScalePlazaDemo();
            return;
        }
        if (mode == 33)
        {
            // R5 LOD showcase: two LOD groups picking Torus / Sphere / Cube by projected screen height
            InitLodFieldDemo();
            return;
        }
        if (mode == 34)
        {
            // R6 material ecosystem + Rendering Debugger panel (keyword variants, custom function, decal, particles, post graph)
            InitMaterialShowcaseDemo();
            return;
        }
        if (mode == 35)
        {
            // Khronos Sponza atrium: architectural benchmark scene rendered with the full feature stack
            InitSponzaAtriumDemo();
            return;
        }
        if (mode == 36)
        {
            // Khronos PBR material lineup: DamagedHelmet / BoomBox / WaterBottle on a glossy studio floor
            InitPbrLineupDemo();
            return;
        }






        if (mode == 29)
        {
            // R2 graph showcase scene in the editor: custom Light stage, blend_add unshaded hologram, displaced cutout, cull_front
            var scene = BuildGraphShowcase(out _);
            AssignScene(scene);
            ResetSceneCamera(new Vector3(0.0f, 1.15f, 0.55f), 0f, 4.5f, 6.9f);
            ResetUndoBaseline();
            Input.SetMouse(new Vector2(8, 8));
            return;
        }
        if (mode == 26)
        {
            // Collider gizmo: Physics Crate selected (Box Collider wireframe + six face handles), framed up close
            var crate = Scene.Find("Physics Crate");
            if (crate != null) Select(crate);
            ResetSceneCamera(new Vector3(-1.2f, 3.9f, -2.0f), -7f, 6f, 5.2f);
            Input.SetMouse(new Vector2(8, 8));
        }
    }

    void UiDemoScript(int frame)
    {
        _udFrame++;
        if (_udMode >= 13) return; // static showcase modes (robot / floating panel): no synthetic clicks
        if (_udMode == 3)
        {
            if (_udFrame == 30) StartPlay();
            return;
        }
        if (_udMode >= 7 && _udMode <= 9)
        {
            // 7 = Texture asset import settings, 8 = Material editor (Standard), 9 = Model import settings
            if (_udFrame == 30)
            {
                string nm = _udMode == 7 ? "Bricks" : _udMode == 8 ? "Copper" : "Torus";
                var en = AssetDatabase.Entries.FirstOrDefault(e => e.Name == nm);
                if (en != null) OpenAssetInspector(en);
                Input.SetMouse(new Vector2(8, 8));
            }
            return;
        }
        if (_udMode == 10 || _udMode == 11 || _udMode == 12)
        {
            // 10 = Shader Graph editor (Fragment stage + WGSL preview), 11 = Rim Glow material inspector (+ live rim glow on the ball),
            // 12 = Shader Graph editor (Vertex stage + WGSL preview)
            if (_udFrame == 28)
            {
                if (_udMode == 11)
                {
                    var me = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Rim Glow" && e.Kind == AssetKind.Material);
                    if (me != null) OpenAssetInspector(me);
                }
                else
                {
                    var ge = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Rim Glow" && e.Kind == AssetKind.Shader);
                    if (ge != null)
                    {
                        OpenShaderGraph(ge);
                        GraphShowCode = true;
                        if (_udMode == 12)
                        {
                            SetGraphStage(ShaderStages.Vertex);
                            var add = GraphData?.Nodes.FirstOrDefault(n => n.Type == "add" && ShaderStages.Normalize(n.Stage) == ShaderStages.Vertex);
                            if (add != null) SelectGraphNode(add.Id);
                        }
                        else
                        {
                            var fres = GraphData?.Nodes.FirstOrDefault(n => n.Type == "fresnel");
                            if (fres != null) SelectGraphNode(fres.Id);
                        }
                    }
                }
                Input.SetMouse(new Vector2(8, 8));
            }
            return;
        }
        if (_udMode == 6)
        {
            // 6 = Editor Style dialog (--udFont / --udAccent allow previewing other styles via environment-free args handled below)
            if (_udFrame == 30) OpenEditorStyle();
            if (_udFrame == 40 && Panels.TryGetStylePart("preset:" + (_udAccentPreset >= 0 ? _udAccentPreset : 1), out var presetR)) Input.SetMouse(presetR.center);
            return;
        }
        if (_udMode == 1 && _udFrame == 30 && Panels.TryGetObjectFieldRect("material", out var mf)) Input.SetMouse(mf.center);
        if (_udMode == 2 && _udFrame == 30) Input.SetMouse(new Vector2(_rectToolbar.xMax - 40, _rectToolbar.y + 25));
        if (_udMode == 0 && _udFrame == 30)
        {
            var mr = Scene.Find("Pillar Left")?.GetComponent<MeshRenderer>();
            if (mr != null && Gui.TryGetColorSwatchRect(mr.InstanceId + "/tint", out var sw)) Input.SetMouse(sw.center);
        }
        if (_udMode == 4 && _udFrame == 30 && Gui.TryGetDropdownRect("go-tag", out var tagDd)) Input.SetMouse(tagDd.center);
        if (_udMode == 5 && _udFrame == 30)
        {
            var gold = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
            if (gold != null) OpenAssetInspector(gold);
            Input.SetMouse(new Vector2(8, 8));
        }
        if (_udMode != 5 && _udFrame == 31) Input.MouseDown(0);
        if (_udMode != 5 && _udFrame == 32) Input.MouseUp(0);

        if (_udMode == 4 && _udFrame == 38 && Gui.TryGetDropdownItemRect("go-tag", Tags.Count, out var addItem))
        {
            Input.SetMouse(addItem.center); Input.MouseDown(0);
        }
        if (_udMode == 4 && _udFrame == 39) Input.MouseUp(0);

        if (_udMode == 5 && _udFrame == 40 && Panels.TryGetObjectFieldRect("pick-albedo", out var af))
        {
            Input.SetMouse(af.center); Input.MouseDown(0);
        }
        if (_udMode == 5 && _udFrame == 41) Input.MouseUp(0);
        if (_udMode == 5 && _udFrame == 46 && Panels.TryGetMapPickerItemRect("pick-albedo", 2, out var texRow))
            Input.SetMouse(texRow.center);

        if (_udMode == 0 && _udFrame == 40)
        {
            var mr = Scene.Find("Pillar Left")?.GetComponent<MeshRenderer>();
            if (mr != null && Gui.TryGetColorPickerPart(mr.InstanceId + "/tint", "sv", out var sv))
                Input.SetMouse(new Vector2(sv.x + sv.width * 0.72f, sv.y + sv.height * 0.34f));
        }
        if (_udMode == 1 && _udFrame == 40 && Panels.TryGetAssetPickerItemRect("material", "Copper", out var row))
            Input.SetMouse(row.center);
    }
}
