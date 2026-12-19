using System.Text.Json;
using System.Text.Json.Nodes;
using Orion.Assets;
using Orion.Animation;
using Orion.Rendering;
using Orion.UI;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    // ================================================================== undo / redo
    public readonly UndoSystem Undo = new();
    string _lastSceneJson = "";
    string _undoLabel;
    bool _undoRestoring;
    readonly Dictionary<string, string> _matBaseline = new();
    string _animBaselineJson = "";
    static readonly JsonSerializerOptions IndentOpts = new() { WriteIndented = true };

    /// <summary>True while the animation preview is paused (e.g. while the user drags the gizmo on the animated object).</summary>
    public bool AnimPreviewPaused { get; private set; }
    public void PauseAnimPreview()
    {
        if (AnimPreviewPaused) return;
        AnimPreviewPaused = true;
        // snapshot semantics change (animated root transform is now tracked) -> rebase before any drag delta is applied
        _lastSceneJson = SnapshotSceneJson();
    }
    public void ResumeAnimPreview()
    {
        if (!AnimPreviewPaused) return;
        AnimPreviewPaused = false;
        _lastSceneJson = SnapshotSceneJson();
    }

    public void SetUndoLabel(string label) => _undoLabel = label;
    public string UndoLabelText => Undo.CanUndo ? Undo.UndoLabel : "";
    public string RedoLabelText => Undo.CanRedo ? Undo.RedoLabel : "";

    public static string ClipJson(AnimationClipData clip) => clip.ToJson().ToJsonString(IndentOpts);
    public static string MaterialJson(MaterialData data) => data.ToJson().ToJsonString(IndentOpts);

    /// <summary>Serializes the scene for undo diffing while neutralizing the animation-preview driven root transform.</summary>
    string SnapshotSceneJson()
    {
        if (Scene == null) return "";
        Transform t = (AnimClip != null && AnimRuntime != null && !AnimPreviewPaused) ? AnimationTarget?.Transform : null;
        Vector3 p = Vector3.zero; Quaternion r = Quaternion.identity; Vector3 s = Vector3.one;
        if (t != null)
        {
            p = t.LocalPosition; r = t.LocalRotation; s = t.LocalScale;
            t.LocalPosition = Vector3.zero; t.LocalRotation = Quaternion.identity; t.LocalScale = Vector3.one;
        }
        string json = SceneSerializer.Save(Scene);
        if (t != null) { t.LocalPosition = p; t.LocalRotation = r; t.LocalScale = s; }
        return json;
    }

    /// <summary>Compares the current scene against the last snapshot and records an undo step if something changed.</summary>
    public void SyncUndoNow()
    {
        if (Scene == null) return;
        string cur = SnapshotSceneJson();
        if (cur == _lastSceneJson) return;
        string label = _undoLabel ?? ("Edit " + (SelectedObject != null ? SelectedObject.Name : (Scene.Name ?? "Scene")));
        _undoLabel = null;
        var op = new UndoOp
        {
            Kind = UndoKind.Scene, Before = _lastSceneJson, After = cur,
            SelPath = SelectedObject != null ? SelectedObject.Transform.GetPath() : "",
            AnimClipGuid = AnimClipGuid,
            AnimTargetPath = AnimationTarget != null ? AnimationTarget.Transform.GetPath() : ""
        };
        var e = new UndoEntry { Label = label };
        e.Ops.Add(op);
        Undo.Push(e, _clock.Elapsed.TotalSeconds);
        _lastSceneJson = cur;
    }

    public void ResetUndoBaseline() => _lastSceneJson = SnapshotSceneJson();

    public void UndoAction()
    {
        if (Playing) return;
        SaveAnimClip();
        var e = Undo.Undo();
        if (e == null) return;
        _undoRestoring = true;
        try { foreach (var op in e.Ops) ApplyUndoOp(op, true); }
        finally { _undoRestoring = false; }
        _lastSceneJson = SnapshotSceneJson();
        _undoLabel = null;
        Debug.Log("Undo: " + e.Label);
    }

    public void RedoAction()
    {
        if (Playing) return;
        SaveAnimClip();
        var e = Undo.Redo();
        if (e == null) return;
        _undoRestoring = true;
        try { foreach (var op in e.Ops) ApplyUndoOp(op, false); }
        finally { _undoRestoring = false; }
        _lastSceneJson = SnapshotSceneJson();
        _undoLabel = null;
        Debug.Log("Redo: " + e.Label);
    }

    void ApplyUndoOp(UndoOp op, bool undo)
    {
        string json = undo ? op.Before : op.After;
        switch (op.Kind)
        {
            case UndoKind.Scene:
                {
                    var fp = Scene?.FilePath;
                    var ns = SceneSerializer.Load(json, fp);
                    AssignScene(ns);
                    if (!string.IsNullOrEmpty(op.AnimClipGuid) && AssetDatabase.GetEntry(op.AnimClipGuid) != null)
                    {
                        GameObject tgt = null;
                        if (!string.IsNullOrEmpty(op.AnimTargetPath)) tgt = ns.Find(op.AnimTargetPath);
                        SetAnimClip(op.AnimClipGuid, tgt);
                    }
                    if (!string.IsNullOrEmpty(op.SelPath))
                    {
                        var go = ns.Find(op.SelPath);
                        if (go != null) Select(go);
                    }
                    break;
                }
            case UndoKind.Material:
                AssetDatabase.ReplaceAssetText(op.Guid, json);
                _matBaseline[op.Guid] = json;
                break;
            case UndoKind.Animation:
                AssetDatabase.ReplaceAssetText(op.Guid, json);
                if (AnimClipGuid == op.Guid)
                {
                    ReloadAnimClip();
                    _animBaselineJson = AnimClip != null ? ClipJson(AnimClip) : "";
                    if (AnimRuntime != null) { AnimRuntime.Clip = AnimClip; SampleAnimation(); }
                }
                break;
            case UndoKind.ShaderGraph:
                AssetDatabase.ReplaceAssetText(op.Guid, json); // fires Imported for shader assets -> renderer recompiles
                if (GraphGuid == op.Guid) ReloadActiveGraphFromDisk();
                break;
            case UndoKind.Controller:
                ApplyControllerUndoJson(op.Guid, json);
                break;
        }
    }

    public void TrackMaterialBaseline(string guid, MaterialData data)
    {
        if (!_matBaseline.ContainsKey(guid)) _matBaseline[guid] = MaterialJson(data);
    }

    public void PushAssetUndo(UndoKind kind, string guid, string before, string after, string label)
    {
        if (before == null || after == null || before == after) return;
        var op = new UndoOp { Kind = kind, Guid = guid, Before = before, After = after };
        var e = new UndoEntry { Label = label };
        e.Ops.Add(op);
        Undo.Push(e, _clock.Elapsed.TotalSeconds);
    }

    // ================================================================== layout persistence
    string LayoutPath => Path.Combine(ProjectRoot, "Library", "EditorLayout.json");

    public void SaveLayout()
    {
        try
        {
            static JsonArray Arr(Vector3 v) => new JsonArray(v.x, v.y, v.z);
            var o = new JsonObject
            {
                ["projectFolder"] = ProjectFolder, ["tool"] = Tool,
                ["pivotCenter"] = PivotCenter, ["localSpace"] = LocalSpace,
                ["grid"] = SceneGrid, ["shadows"] = SceneShadows, ["ssao"] = SceneSsao, ["bloom"] = SceneBloom, ["gizmos"] = SceneGizmos,
                ["selectionPath"] = SelectedObject != null ? SelectedObject.Transform.GetPath() : "",
                ["animClipGuid"] = AnimClipGuid ?? "",
                ["animTargetPath"] = AnimationTarget != null ? AnimationTarget.Transform.GetPath() : "",
                ["graphGuid"] = GraphGuid ?? "",
                ["animSelectedBinding"] = AnimSelectedBinding, ["animTime"] = AnimTime,
                ["hiddenLayers"] = new JsonArray(HiddenLayers.OrderBy(h => h).Select(h => (JsonNode)h).ToArray()),
                ["dock"] = Dock.Save(),
                ["camPos"] = Arr(_camPos), ["camTarget"] = Arr(_camTarget),
                ["camYaw"] = _camYaw, ["camPitch"] = _camPitch, ["camDist"] = _camDist
            };
            Directory.CreateDirectory(Path.GetDirectoryName(LayoutPath)!);
            File.WriteAllText(LayoutPath, o.ToJsonString(IndentOpts));
        }
        catch { }
    }

    static Vector3 Vec3(JsonNode n, Vector3 def)
    {
        if (n is JsonArray a && a.Count >= 3) return new Vector3((float)a[0], (float)a[1], (float)a[2]);
        return def;
    }

    /// <summary>Restores saved editor layout (docking tree, floating panels, camera, selection/animation).</summary>
    public bool TryLoadLayout()
    {
        try
        {
            if (!File.Exists(LayoutPath)) return false;
            var o = JsonNode.Parse(File.ReadAllText(LayoutPath)) as JsonObject;
            if (o == null) return false;
            ProjectFolder = S(o, "projectFolder", ProjectFolder);
            Tool = I(o, "tool", Tool); PivotCenter = B(o, "pivotCenter", PivotCenter); LocalSpace = B(o, "localSpace", LocalSpace);
            SceneGrid = B(o, "grid", SceneGrid); SceneShadows = B(o, "shadows", SceneShadows); SceneSsao = B(o, "ssao", SceneSsao); SceneBloom = B(o, "bloom", SceneBloom);
            SceneGizmos = B(o, "gizmos", SceneGizmos);
            if (o["dock"] is JsonObject dockObj)
            {
                if (!Dock.Load(dockObj)) Dock.ResetDefault();
            }
            HiddenLayers.Clear();
            if (o["hiddenLayers"] is JsonArray hla) foreach (var h in hla) { int li = (int)h; if (li >= 0 && li < 32) HiddenLayers.Add(li); }
            if (o["camPos"] != null)
            {
                _camPos = Vec3(o["camPos"], _camPos);
                _camTarget = Vec3(o["camTarget"], _camTarget);
                _camYaw = F(o, "camYaw", _camYaw); _camPitch = F(o, "camPitch", _camPitch);
                _camDist = Mathf.Clamp(F(o, "camDist", _camDist), 0.25f, 120f);
            }
            string graphGuid = S(o, "graphGuid", "");
            if (!string.IsNullOrEmpty(graphGuid))
            {
                var ge = AssetDatabase.GetEntry(graphGuid);
                if (ge != null && ge.Kind == AssetKind.Shader) LoadGraphForEditing(graphGuid);
            }
            bool restored = false;
            string selPath = S(o, "selectionPath", "");
            GameObject selGo = string.IsNullOrEmpty(selPath) ? null : Scene.Find(selPath);
            if (selGo != null) { Select(selGo); restored = true; }
            string clipGuid = S(o, "animClipGuid", "");
            if (!string.IsNullOrEmpty(clipGuid) && AssetDatabase.GetEntry(clipGuid) != null)
            {
                string tp = S(o, "animTargetPath", "");
                GameObject tgt = string.IsNullOrEmpty(tp) ? null : Scene.Find(tp);
                if (tgt == null) tgt = selGo;
                SetAnimClip(clipGuid, tgt);
                if (AnimClip != null)
                {
                    AnimSelectedBinding = Mathf.Clamp(I(o, "animSelectedBinding", 0), 0, Math.Max(0, AnimClip.Bindings.Count - 1));
                    AnimTime = Mathf.Clamp(F(o, "animTime", 0f), 0, AnimClip.Length);
                    SampleAnimation();
                }
                restored = true;
            }
            return restored;
        }
        catch { return false; }
    }

    static float F(JsonObject o, string k, float def) => o[k] != null ? (float)o[k] : def;
    static int I(JsonObject o, string k, int def) => o[k] != null ? (int)o[k] : def;
    static bool B(JsonObject o, string k, bool def) => o[k] != null ? (bool)o[k] : def;
    static string S(JsonObject o, string k, string def) => o[k] != null ? (string)o[k] : def;

    // ================================================================== built-in self test (--selftest)
    public int RunSelfTest()
    {
        int fails = 0;
        void Check(bool cond, string name) { if (!cond) { fails++; Debug.LogError("SELFTEST FAIL: " + name); } else Debug.Log("SELFTEST ok: " + name); }
        try
        {
            // ---- sampler validation: Bilinear filtering (linear min/mag + nearest mip) must clamp anisotropy to 1.
            // WebGPU rejects maxAnisotropy > 1 unless mag, min AND mipmap filters are all linear; an invalid sampler
            // poisons every material bind group using it, so the whole scene stops drawing (only gizmo overlays remain).
            unsafe
            {
                int gpuErr0 = Orion.Rendering.Gpu.ValidationErrorCount;
                var smpTri = Orion.Rendering.GpuSamplers.Get(TextureWrapMode.Repeat, TextureFilterMode.Trilinear, 8);
                var smpBil = Orion.Rendering.GpuSamplers.Get(TextureWrapMode.Repeat, TextureFilterMode.Bilinear, 8);
                var smpPnt = Orion.Rendering.GpuSamplers.Get(TextureWrapMode.Clamp, TextureFilterMode.Point, 8);
                Orion.Rendering.Gpu.Poll();
                Check(smpTri != null && smpBil != null && smpPnt != null, "samplers for Trilinear / Bilinear / Point textures are created");
                Check(Orion.Rendering.Gpu.ValidationErrorCount == gpuErr0, "Bilinear sampler with aniso level 8 causes no WebGPU validation error");
            }
            // ---- glTF PBR texture import (reference models: external .gltf + embedded .glb)
            {
                var pbrE = AssetDatabase.GetEntryByPath("Assets/Models/OrionPBR/OrionPBR.gltf");
                var pbr = pbrE != null ? AssetDatabase.LoadModel(pbrE.Guid) : null;
                Check(pbr != null && pbr.Materials.Count == 3 && pbr.Mesh.SubMeshes.Count == 3, "OrionPBR.gltf imported: 3 materials / 3 sub-meshes");
                if (pbr != null && pbr.Materials.Count == 3)
                {
                    var alloy = pbr.Materials[0]; var copper = pbr.Materials[1]; var holo = pbr.Materials[2];
                    Check(AssetDatabase.GetEntry(alloy.AlbedoMap) != null && AssetDatabase.GetEntry(alloy.NormalMap) != null && AssetDatabase.GetEntry(alloy.OrmMap) != null && AssetDatabase.GetEntry(alloy.EmissiveMap) != null,
                        "AnodizedAlloy material has albedo + normal + ORM + emissive texture assets");
                    var albEntry = AssetDatabase.GetEntry(alloy.AlbedoMap);
                    Check(albEntry != null && albEntry.RelativePath == "Assets/Models/OrionPBR/Albedo.png", "external PNG textures are referenced directly without a duplicate copy (" + albEntry?.RelativePath + ")");
                    Check(AssetDatabase.GetTextureSettings(alloy.NormalMap).Type == TextureType.NormalMap && AssetDatabase.LoadTexInfo(alloy.NormalMap)?.Format == TexFormat.BC5, "normal map texture imported as NormalMap type (BC5 artifact)");
                    var ormArt = AssetDatabase.LoadTexInfo(alloy.OrmMap);
                    Check(AssetDatabase.GetTextureSettings(alloy.OrmMap).Type == TextureType.LinearData && ormArt != null && ormArt.Format == TexFormat.RGBA8, "packed ORM texture imported as uncompressed linear RGBA8 (lossless data channels)");
                    Check(copper.OrmMap != alloy.OrmMap && AssetDatabase.GetEntry(copper.OrmMap) != null, "metallic/roughness factors are baked into a per-material ORM composite (BrushedCopper)");
                    Check(MathF.Abs(copper.Smoothness - 0.28f) < 1e-3f && MathF.Abs(alloy.EmissionIntensity - 2.4f) < 1e-3f, $"glTF factors & KHR_materials_emissive_strength converted (Smoothness={copper.Smoothness:F2}, Emission={alloy.EmissionIntensity:F2})");
                    Check(holo.RenderingMode == "Transparent" && holo.DoubleSided && AssetDatabase.GetEntry(holo.EmissiveMap) != null, "HoloPanel: alphaMode BLEND -> Transparent + doubleSided + emissive texture");
                }
                var orbE = AssetDatabase.GetEntryByPath("Assets/Models/OrionOrb/OrionOrb.glb");
                var orb = orbE != null ? AssetDatabase.LoadModel(orbE.Guid) : null;
                var orbMat = orb != null && orb.Materials.Count > 0 ? orb.Materials[0] : null;
                Check(orbMat != null && AssetDatabase.GetEntry(orbMat.AlbedoMap) != null && AssetDatabase.GetEntry(orbMat.NormalMap) != null && AssetDatabase.GetEntry(orbMat.OrmMap) != null && AssetDatabase.GetEntry(orbMat.EmissiveMap) != null,
                    "OrionOrb.glb: embedded PNG images extracted as texture assets and wired into the material");
                var genTex = orbE != null ? AssetDatabase.GetGeneratedTextures(orbE.Guid) : new List<AssetEntry>();
                Check(genTex.Count == 4 && genTex.All(t => File.Exists(AssetDatabase.ArtifactPath(t.Guid, ".tex"))), "4 generated textures under OrionOrb/Textures are imported with artifacts (" + genTex.Count + ")");
                Check(orbMat != null && MathF.Abs(orbMat.EmissionIntensity - 2.6f) < 1e-3f && MathF.Abs(orbMat.OcclusionStrength - 0.9f) < 1e-3f, "OrionOrb emissive strength / occlusion strength preserved");
                var mj = orbMat?.ToJson();
                Check(mj != null && mj["emissiveMap"] != null && MaterialData.FromJson(mj).EmissiveMap == orbMat.EmissiveMap, "MaterialData JSON round-trip keeps emissiveMap");
            }
            // ---- Shader Graph schema: version / shaderType fields + reserved light stage (existing graphs stay spatial)
            {
                var g = ShaderGraphLibrary.CreateRimGraph("Schema Test");
                var gj = g.ToJson();
                Check((int)gj["version"] == ShaderGraphData.CurrentVersion && (string)gj["shaderType"] == ShaderTypes.Spatial, "new shader graphs write version + shaderType=spatial");
                var legacy = JsonNode.Parse("{\"name\":\"Legacy\"}") as JsonObject;
                var gl = ShaderGraphData.FromJson(legacy);
                Check(gl.Version == 1 && gl.ShaderType == ShaderTypes.Spatial && gl.Master != null && gl.VertexMaster != null, "legacy shader graph JSON (no version/shaderType) loads as version 1 / spatial with both masters");
                var rt = ShaderGraphData.FromJson(g.ToJson());
                Check(rt.Version == ShaderGraphData.CurrentVersion && rt.ShaderType == ShaderTypes.Spatial && rt.Nodes.Count == g.Nodes.Count, "shader graph JSON round-trip keeps schema fields");
                Check(ShaderStages.All.Contains(ShaderStages.Light) && ShaderStages.Known.Length == 3 && ShaderTypes.All.Contains(ShaderTypes.Post) && ShaderTypes.All.Contains(ShaderTypes.Sky),
                    "Shader Graph exposes Fragment / Vertex / Light stages (post / sky shader types stay reserved)");
                Check(gl.LightMaster != null && gl.LightMaster.Stage == ShaderStages.Light, "legacy graph gets an empty Light Output node (built-in PBR lighting)");
            }
            // ---- Shader Graph R2: Light stage (Godot light()-style), render_mode constants, geometry pass templates
            {
                string tpl = ShaderLibrary.GetRaw("GraphPBR") ?? "";
                var rim = ShaderGraphLibrary.CreateRimGraph("Rim Test");
                var rr = ShaderGraphCompiler.Compile(rim, tpl);
                Check(rr.Ok && rr.Wgsl.Contains("color += (kd * diffColor / PI + spec) * radiance * NdotL * shadow;") && !rr.Wgsl.Contains("lcDiffuseOut") && !rr.Wgsl.Contains("@@"),
                    "legacy (no Light stage) graph keeps the built-in PBR loop verbatim");
                Check(rr.Ok && rr.Wgsl.Contains("const GRAPH_UNSHADED: bool = false;") && rr.Wgsl.Contains("const GRAPH_SHADOWS_DISABLED: bool = false;"),
                    "render_mode constants are injected (all disabled for a default graph)");
                Check(Renderer.ValidateShaderGraph(rim) == "", "Rim Glow graph validates on the GPU (forward + shadow / depth geometry modules)");

                var lg = ShaderGraphLibrary.CreateDefaultGraph("Custom Light Test");
                lg.SetRenderMode(ShaderRenderModes.ShadowsDisabled, true);
                lg.SetRenderMode(ShaderRenderModes.AmbientLightDisabled, true);
                var lm = lg.LightMaster;
                var nAlb = lg.AddNode("surface_albedo", 40, 100, ShaderStages.Light);
                var nLc = lg.AddNode("light_color", 40, 200, ShaderStages.Light);
                var nLd = lg.AddNode("light_direction", 40, 300, ShaderStages.Light);
                var nNd = lg.AddNode("dot", 40, 400, ShaderStages.Light);
                var nSn = lg.AddNode("surface_normal", 40, 500, ShaderStages.Light);
                var nMul = lg.AddNode("multiply", 230, 120, ShaderStages.Light);
                lg.Connect(nAlb.Id, 0, nMul.Id, 0);
                lg.Connect(nLc.Id, 0, nMul.Id, 1);
                lg.Connect(nSn.Id, 0, nNd.Id, 0);
                lg.Connect(nLd.Id, 0, nNd.Id, 1);
                lg.Connect(nMul.Id, 0, lm.Id, 0);
                lg.Connect(nNd.Id, 0, lm.Id, 1); // float auto-promotes to vec3f for Specular
                var lr = ShaderGraphCompiler.Compile(lg, tpl);
                Check(lr.Ok && lr.Wgsl.Contains("color += (lcDiffuseOut + lcSpecularOut) * lcRadiance;") && lr.Wgsl.Contains("let lcDiffuseOut: vec3f = ") && lr.Wgsl.Contains("const GRAPH_SHADOWS_DISABLED: bool = true;") && lr.Wgsl.Contains("const GRAPH_AMBIENT_DISABLED: bool = true;") && lr.Wgsl.Contains("lcDefaultSpecular"),
                    "custom Light stage replaces the PBR loop with the generated per-light code and honours render_mode constants");
                string lv = Renderer.ValidateShaderGraph(lg);
                Check(lv == "", "custom Light stage graph compiles on the GPU (forward + geometry passes): " + lv.Replace('\n', ' '));

                // light-specific nodes are only available in the Light stage
                var defLc = ShaderGraphLibrary.GetDef("light_color");
                Check(defLc != null && ShaderGraphLibrary.AllowedInStage(defLc, ShaderStages.Light) && !ShaderGraphLibrary.AllowedInStage(defLc, ShaderStages.Fragment)
                    && ShaderGraphLibrary.AllowedInStage(ShaderGraphLibrary.GetDef("dot"), ShaderStages.Light) && !ShaderGraphLibrary.AllowedInStage(ShaderGraphLibrary.GetDef("light_master"), ShaderStages.Fragment),
                    "Light stage inputs are only offered in the Light stage; shared math nodes work in all three stages");

                // render_mode JSON round-trip
                lg.SetRenderMode(ShaderRenderModes.BlendAdd, true);
                lg.SetRenderMode(ShaderRenderModes.CullFront, true);
                var rt2 = ShaderGraphData.FromJson(lg.ToJson());
                Check(rt2.HasRenderMode(ShaderRenderModes.ShadowsDisabled) && rt2.HasRenderMode(ShaderRenderModes.BlendAdd) && rt2.HasRenderMode(ShaderRenderModes.CullFront) && rt2.LightMaster != null && rt2.HasCustomLight,
                    "render_mode list + Light stage round-trip through JSON");

                // render_mode -> render state resolution (SceneRenderer.BuildGraphConfig)
                var rc = ShaderGraphLibrary.CreateDefaultGraph("RenderMode Config");
                rc.SetRenderMode(ShaderRenderModes.BlendAdd, true);
                var cfg = SceneRenderer.BuildGraphConfig(rc, new MaterialData { RenderingMode = "Transparent", DoubleSided = false });
                Check(cfg.ForcedTransparent && cfg.BlendFixed && cfg.Blend == BlendKind.Additive && cfg.Cull == Silk.NET.WebGPU.CullMode.Back && !cfg.HasCustomVertex && !cfg.ForceGraphGeometry,
                    "blend_add forces the transparent pass with additive blending (opaque component not needed for shadows)");
                rc.SetRenderMode(ShaderRenderModes.BlendAdd, false);
                rc.SetRenderMode(ShaderRenderModes.CullDisabled, true);
                var vm0 = rc.VertexMaster;
                var cVec = rc.AddNode("const_vec3", 0, 0, ShaderStages.Vertex);
                rc.Connect(cVec.Id, 0, vm0.Id, 0);
                var cfg2 = SceneRenderer.BuildGraphConfig(rc, new MaterialData { RenderingMode = "Cutout", DoubleSided = false });
                Check(cfg2.CullFixed && cfg2.Cull == Silk.NET.WebGPU.CullMode.None && cfg2.Cutout && cfg2.HasCustomVertex && cfg2.ForceGraphGeometry,
                    "cull_disabled + vertex graph + Cutout resolves to two-sided graph geometry pipelines (shadow / depth / mask)");
                rc.SetRenderMode(ShaderRenderModes.DepthDrawNever, true);
                rc.SetRenderMode(ShaderRenderModes.DepthTestDisabled, true);
                var cfg3 = SceneRenderer.BuildGraphConfig(rc, new MaterialData());
                Check(cfg3.DepthWrite == 2 && cfg3.DepthTestDisabled, "depth_draw_never + depth_test_disabled resolve to the depth state flags");
                var cfgStd = SceneRenderer.BuildGraphConfig(null, new MaterialData { RenderingMode = "Opaque", DoubleSided = true });
                Check(!cfgStd.CullFixed && cfgStd.Cull == Silk.NET.WebGPU.CullMode.None && !cfgStd.ForcedTransparent && !cfgStd.ForceGraphGeometry, "Standard materials keep material-driven two-sided culling");
            }
            // ---- R3: HDRI environment (.hdr RGBE decode, CPU mip chain, SH9 irradiance)
            {
                var hdrE = AssetDatabase.GetEntryByPath("Assets/Textures/Studio.hdr");
                Check(hdrE != null && hdrE.Kind == AssetKind.Texture, "Studio.hdr HDRI is registered as a texture asset");
                var hdrImg = hdrE != null && File.Exists(hdrE.FullPath) ? HdrImage.Load(hdrE.FullPath) : null;
                Check(hdrImg != null && hdrImg.Width == 512 && hdrImg.Height == 256 && hdrImg.Rgb.Length == 512 * 256 * 3, "Radiance RGBE .hdr decodes to linear RGB floats");
                var envData = hdrImg != null ? EnvironmentMapData.Build(hdrImg) : null;
                Check(envData != null && envData.MipCount >= 5 && envData.MipW[envData.MipCount - 1] <= 16 && envData.MipRgba16F[0].Length == 512 * 256 * 8 && envData.MipRgba16F[1].Length == 256 * 128 * 8,
                    $"CPU box-filtered RGBA16F mip chain generated ({envData?.MipCount} mips, {envData?.MipRgba16F[0].Length / 8} -> {envData?.MipRgba16F[envData.MipCount - 1].Length / 8} texels)");
                Check(envData != null && envData.MaxLuminance > 5f && envData.Sh[0] > 0.1f && envData.Sh[0] < 8f && (envData.Sh[3] > -0.01f) && envData.MipRgba16F != null,
                    $"SH9 irradiance + HDR range computed (Lmax={envData?.MaxLuminance:F1}, SH00={envData?.Sh[0]:F2})");
                var hdrJson = hdrE != null ? hdrE.RelativePath : "";
                Check(hdrJson == "Assets/Textures/Studio.hdr" && AssetDatabase.GetGuid(hdrJson) == hdrE?.Guid, "HDRI asset has a stable project GUID");
            }
            // ---- R4: temporal & post-processing assets / data
            {
                var lutE = AssetDatabase.GetEntryByPath("Assets/Luts/Film Warm.cube");
                string lutText = lutE != null && File.Exists(lutE.FullPath) ? File.ReadAllText(lutE.FullPath) : "";
                int lutLines = lutText.Split('\n').Count(l => l.Length > 0 && char.IsDigit(l[0]));
                Check(lutE != null && lutE.Kind == AssetKind.Texture && lutText.Contains("LUT_3D_SIZE 17") && lutLines == 17 * 17 * 17,
                    $"Film Warm .cube 3D LUT asset registered and well-formed ({lutLines} entries)");
                var lit = new SceneLighting();
                Check(lit.IsDefault, "default SceneLighting serializes no lighting block");
                var lit2 = new SceneLighting { Taa = true, AutoExposure = true, Ssr = true, SsrIntensity = 0.9f, SsrMaxDistance = 12f, LutGuid = lutE?.Guid ?? "", LutIntensity = 0.8f };
                Check(!lit2.IsDefault && lit2.Clone().Taa && lit2.Clone().AutoExposure && lit2.Clone().Ssr && lit2.Clone().LutGuid == lit2.LutGuid,
                    "SceneLighting R4 flags (taa/autoExposure/ssr/lut) clone & break IsDefault");
                Check(System.Runtime.InteropServices.Marshal.SizeOf<Orion.Rendering.FrameUniforms>() == 1264,
                    $"FrameUniforms layout matches WGSL (1264 bytes with debugParams + prevViewProj, in {System.Runtime.InteropServices.Marshal.SizeOf<Orion.Rendering.FrameUniforms>()} bytes)");
                var r4Settings = new RenderSettings { Taa = true, AutoExposure = true, Ssr = true, DebugView = 3, Instancing = true };
                Check(r4Settings.Taa && r4Settings.Ssr && r4Settings.DebugView == 3 && RenderSettingsDefaultsOff(), "RenderSettings R4 post-processing flags exist (TAA/SSR/AutoExposure/DebugView/Instancing)");
            }
            // ---- R5: LOD group + vertex layout slimming
            {
                var lodGo = new GameObject("LOD Test");
                var lg = (LODGroup)lodGo.AddComponent(new LODGroup { MaterialGuid = "mat-guid" });
                lg.Levels.Add(new LodLevel { MeshGuid = "hi", ScreenRelativeTransitionHeight = 0.2f });
                lg.Levels.Add(new LodLevel { MeshGuid = "lo", ScreenRelativeTransitionHeight = 0.05f });
                var lj = ComponentSerializer.Save(lg);
                var lgo = new GameObject("LOD RoundTrip");
                var lback = ComponentSerializer.Load(lgo, lj) as LODGroup;
                Check(lback != null && lback.Levels.Count == 2 && lback.Levels[0].MeshGuid == "hi" && MathF.Abs(lback.Levels[1].ScreenRelativeTransitionHeight - 0.05f) < 1e-5f && lback.MaterialGuid == "mat-guid",
                    "LODGroup serializes / deserializes levels and material override");
                Check(lg.SelectLod(0.3f) == 0 && lg.SelectLod(0.1f) == 1 && lg.SelectLod(0.01f) == 1, "LODGroup.SelectLod picks levels by screen-relative transition heights");
                lg.ApplySelection(0, 0.3f); lg.ApplySelection(0, 0.25f); lg.ApplySelection(1, 0.1f);
                Check(lg.SwitchCount == 2 && lg.CurrentLod == 1, "LODGroup switch diagnostics update only when the selected level changes");
                Check(SceneRenderer.GpuVertexStride == 36 && SceneRenderer.GpuVertexStride < Vertex.SizeInBytes, $"GPU vertex layout slimmed to {SceneRenderer.GpuVertexStride}B (CPU Vertex {Vertex.SizeInBytes}B)");
                var r5Defaults = new RenderSettings();
                Check(r5Defaults.Instancing && r5Defaults.HiZOcclusion, "RenderSettings enables automatic instancing and Hi-Z occlusion by default");
            }
            // ---- R6: material ecosystem (post / sky graphs, keyword variants, custom function, pipeline asset, decal / particles)
            {
                var postG = AssetDatabase.LoadShaderGraph(AssetDatabase.GetGuid("Assets/Shaders/Film Post.shadergraph"));
                string postErr = postG != null ? Renderer.ValidateShaderGraph(postG) : "asset missing";
                Check(postG != null && postG.ShaderType == ShaderTypes.Post && postErr == "", "Film Post graph (shaderType post) compiles + validates" + (postErr.Length > 0 ? ": " + postErr : ""));
                var skyG = AssetDatabase.LoadShaderGraph(AssetDatabase.GetGuid("Assets/Shaders/Aurora Sky.shadergraph"));
                string skyErr = skyG != null ? Renderer.ValidateShaderGraph(skyG) : "asset missing";
                Check(skyG != null && skyG.ShaderType == ShaderTypes.Sky && skyErr == "", "Aurora Sky graph (shaderType sky) compiles + validates" + (skyErr.Length > 0 ? ": " + skyErr : ""));
                var kwG = AssetDatabase.LoadShaderGraph(AssetDatabase.GetGuid("Assets/Shaders/Keyword Glow.shadergraph"));
                string tpl = ShaderLibrary.GetRaw("GraphPBR") ?? "";
                var kwOn = kwG != null ? ShaderGraphCompiler.CompileVariant(kwG, tpl, new[] { "GLOW" }) : null;
                var kwOff = kwG != null ? ShaderGraphCompiler.CompileVariant(kwG, tpl, new[] { "PULSE" }) : null;
                Check(kwG != null && kwG.Keywords.Count == 2 && kwOn != null && kwOn.Ok && kwOn.Wgsl.Contains("GRAPH_KW_GLOW: bool = true") && kwOn.Wgsl.Contains("GRAPH_KW_PULSE: bool = false"),
                    "keyword variants inject GRAPH_KW_* compile-time constants (GLOW on / PULSE off)");
                Check(kwOff != null && kwOff.Ok && kwOff.Wgsl.Contains("GRAPH_KW_GLOW: bool = false") && kwOff.Wgsl.Contains("GRAPH_KW_PULSE: bool = true"),
                    "complementary keyword variant flips GRAPH_KW_GLOW / GRAPH_KW_PULSE");
                var cfG = AssetDatabase.LoadShaderGraph(AssetDatabase.GetGuid("Assets/Shaders/Custom Function.shadergraph"));
                var cfRes = cfG != null ? ShaderGraphCompiler.Compile(cfG, tpl) : null;
                string cfErr = cfG != null ? Renderer.ValidateShaderGraph(cfG) : "asset missing";
                Check(cfRes != null && cfRes.Ok && cfRes.Wgsl.Contains("fn sg_custom_3") && cfErr == "", "Custom Function node emits an inline WGSL helper and validates" + (cfErr.Length > 0 ? ": " + cfErr : ""));
                var rp = AssetDatabase.LoadRenderPipeline(AssetDatabase.GetGuid("Assets/Settings/Default Pipeline.renderpipeline"));
                Check(rp != null && rp.Levels.Count == 4 && rp.Levels[0].Name == "Low" && rp.Levels[0].ShadowResolution == 512 && rp.Levels[3].Name == "Ultra" && rp.Levels[3].Taa,
                    "Default Pipeline render pipeline asset loads 4 quality tiers (Low..Ultra)");
                var qs = new RenderSettings();
                if (rp != null) qs.ApplyQuality(rp.LevelAt(1));
                Check(rp != null && qs.ShadowResolution == 1024 && qs.CascadeCount == 3 && qs.PointShadowResolution == 256 && qs.Ssao && qs.Bloom,
                    "RenderSettings.ApplyQuality applies the Medium tier overrides");
                var decGo = new GameObject("Decal RT");
                var dec = (DecalRenderer)decGo.AddComponent(new DecalRenderer { AlbedoMap = "tex-guid", Color = new Color(1f, 0.5f, 0.2f, 0.9f), Opacity = 0.7f, EdgeFade = 0.2f });
                var dBack = ComponentSerializer.Load(new GameObject("Decal RT2"), ComponentSerializer.Save(dec)) as DecalRenderer;
                Check(dBack != null && dBack.AlbedoMap == "tex-guid" && MathF.Abs(dBack.Opacity - 0.7f) < 1e-5f && MathF.Abs(dBack.EdgeFade - 0.2f) < 1e-5f,
                    "DecalRenderer serializes / deserializes texture, tint, opacity and edge fade");
                var psGo = new GameObject("Particles RT");
                var pcomp = (ParticleSystem)psGo.AddComponent(new ParticleSystem { MaxParticles = 64, EmissionRate = 30f, Lifetime = 1.1f, Additive = false, Gravity = new Vector3(0f, -2f, 0f) });
                var pBack = ComponentSerializer.Load(new GameObject("Particles RT2"), ComponentSerializer.Save(pcomp)) as ParticleSystem;
                Check(pBack != null && pBack.MaxParticles == 64 && MathF.Abs(pBack.EmissionRate - 30f) < 1e-5f && !pBack.Additive && MathF.Abs(pBack.Gravity.y + 2f) < 1e-5f,
                    "ParticleSystem serializes / deserializes emitter parameters");
                var litR6 = new SceneLighting { PostGraphGuid = "post-x", SkyGraphGuid = "sky-y" };
                Check(!litR6.IsDefault && litR6.Clone().PostGraphGuid == "post-x" && litR6.Clone().SkyGraphGuid == "sky-y", "SceneLighting post / sky graph GUIDs clone & break IsDefault");
                Check(DockManager.IsValidPanel("debugger"), "Rendering Debugger dock panel is registered");
                var jpgE = AssetDatabase.GetEntryByPath("Assets/Textures/R6 Photo.jpg");
                var jpgDec = jpgE != null && File.Exists(jpgE.FullPath) ? JpegCodec.Decode(File.ReadAllBytes(jpgE.FullPath)) : (0, 0, null);
                bool jpgOk = jpgDec.Item3 != null && jpgDec.Item1 == 96 && jpgDec.Item2 == 64;
                if (jpgOk)
                {
                    byte[] px = jpgDec.Item3;
                    bool Quad(int cx, int cy, int er, int eg, int eb)
                    {
                        int o = (cy * 96 + cx) * 4;
                        return Math.Abs(px[o] - er) <= 26 && Math.Abs(px[o + 1] - eg) <= 26 && Math.Abs(px[o + 2] - eb) <= 26;
                    }
                    jpgOk = Quad(24, 16, 220, 40, 40) && Quad(72, 16, 40, 200, 60) && Quad(24, 48, 50, 70, 220) && Quad(72, 48, 230, 210, 40);
                }
                Check(jpgOk, "baseline JPEG decoder reconstructs the 4 colour quadrants of R6 Photo.jpg");
                Check(jpgE != null && jpgE.Kind == AssetKind.Texture && File.Exists(AssetDatabase.ArtifactPath(jpgE.Guid, ".tex")),
                    "JPG texture asset is imported through the texture pipeline (artifact generated)");
            }
            // ---- professional test scenes (Khronos glTF sample assets)
            {
                var sponzaE = AssetDatabase.GetEntryByPath("Assets/Models/Sponza/Sponza.gltf");
                var sponzaM = sponzaE != null ? AssetDatabase.LoadModel(sponzaE.Guid) : null;
                Check(sponzaM != null && sponzaM.Mesh.VertexCount > 150000 && sponzaM.Mesh.SubMeshes.Count >= 20 && sponzaM.Materials.Count >= 20,
                    $"Khronos Sponza imported ({sponzaM?.Mesh.VertexCount} verts, {sponzaM?.Mesh.SubMeshes.Count} sub-meshes, {sponzaM?.Materials.Count} materials)");
                int sponzaJpg = AssetDatabase.Entries.Count(e => e.RelativePath.StartsWith("Assets/Models/Sponza/") && e.Extension == ".jpg");
                Check(sponzaJpg >= 60, $"Sponza external JPG textures registered as texture assets ({sponzaJpg})");
                var dhE = AssetDatabase.GetEntryByPath("Assets/Models/DamagedHelmet/DamagedHelmet.glb");
                var dhM = dhE != null ? AssetDatabase.LoadModel(dhE.Guid) : null;
                var dhMat = dhM != null && dhM.Materials.Count > 0 ? dhM.Materials[0] : null;
                var dhTexE = dhMat != null && !string.IsNullOrEmpty(dhMat.AlbedoMap) ? AssetDatabase.GetEntry(dhMat.AlbedoMap) : null;
                Check(dhMat != null && dhMat.AlbedoMap.Length > 0 && dhMat.NormalMap.Length > 0 && dhMat.OrmMap.Length > 0 && dhMat.EmissiveMap.Length > 0,
                    "DamagedHelmet glb material has albedo / normal / ORM / emissive texture slots");
                Check(dhTexE != null && dhTexE.Extension == ".png" && dhTexE.RelativePath.StartsWith("Assets/Models/DamagedHelmet/Textures/"),
                    "DamagedHelmet embedded JPEG textures transcoded to PNG + ORM packed");
                var bbM = AssetDatabase.LoadModel(AssetDatabase.GetGuid("Assets/Models/BoomBox/BoomBox.glb"));
                var wbM = AssetDatabase.LoadModel(AssetDatabase.GetGuid("Assets/Models/WaterBottle/WaterBottle.glb"));
                Check(bbM?.Mesh != null && wbM?.Mesh != null, "Khronos BoomBox / WaterBottle glb models imported");
                Check(AssetDatabase.GetEntryByPath("Assets/Scenes/Sponza Atrium.scene") != null && AssetDatabase.GetEntryByPath("Assets/Scenes/PBR Lineup.scene") != null,
                    "Professional showcase scenes exist (Sponza Atrium / PBR Lineup)");
                Check(AssetDatabase.GetEntryByPath("Assets/Scenes/PBR Showcase.scene") == null && AssetDatabase.GetEntryByPath("Assets/Scenes/Graph Showcase.scene") == null
                    && AssetDatabase.GetEntryByPath("Assets/Scenes/Lighting Studio.scene") == null && AssetDatabase.GetEntryByPath("Assets/Scenes/R6 Showcase.scene") == null,
                    "Old procedural showcase scenes removed from Assets/Scenes");
            }
            // ---- scene undo / redo
            var go = Scene.Find("Ball Gold");
            Check(go != null, "scene object found");
            if (go != null)
            {
                Select(go);
                var orig = go.Transform.LocalPosition;
                go.Transform.LocalPosition = orig + new Vector3(2f, 0, 0);
                SetUndoLabel("Move Test");
                SyncUndoNow();
                Check(Undo.CanUndo, "undo entry pushed");
                UndoAction();
                var afterUndo = Scene.Find("Ball Gold");
                Check(afterUndo != null && (afterUndo.Transform.LocalPosition - orig).sqrMagnitude < 1e-6f, "scene undo restored position");
                RedoAction();
                var afterRedo = Scene.Find("Ball Gold");
                Check(afterRedo != null && (afterRedo.Transform.LocalPosition - (orig + new Vector3(2f, 0, 0))).sqrMagnitude < 1e-6f, "scene redo reapplied");
                UndoAction();
            }
            // ---- material undo / redo
            var goldE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
            if (goldE != null)
            {
                var mat = AssetDatabase.LoadMaterial(goldE.Guid);
                TrackMaterialBaseline(goldE.Guid, mat);
                float m0 = mat.Metallic;
                mat.Metallic = 0.25f;
                SaveMaterialLive(goldE.Guid, mat);
                Check(MathF.Abs(AssetDatabase.LoadMaterial(goldE.Guid).Metallic - 0.25f) < 1e-4f, "material edit persisted");
                UndoAction();
                Check(MathF.Abs(AssetDatabase.LoadMaterial(goldE.Guid).Metallic - m0) < 1e-4f, "material undo restored");
                RedoAction();
                Check(MathF.Abs(AssetDatabase.LoadMaterial(goldE.Guid).Metallic - 0.25f) < 1e-4f, "material redo reapplied");
                UndoAction();
            }
            // ---- UIInput: window events delivered between frames are queued and merged into the next frame
            {
                var inp = new UIInput();
                inp.BeginFrame(0.0); inp.EndFrame();                 // frame closed: now "between frames" like real window events
                inp.Scroll(-3f); inp.Char('A'); inp.Char('b'); inp.KeyDown(UIKey.F2);
                inp.BeginFrame(0.016);
                Check(inp.Wheel == -3f && inp.TypedText == "Ab" && inp.KeyPressed(UIKey.F2) && inp.KeyDownNow(UIKey.F2), "between-frame input events (wheel, chars, keys) reach the next frame");
                inp.EndFrame();
                inp.KeyUp(UIKey.F2);
                inp.Scroll(1f); inp.Char('c'); inp.KeyDown(UIKey.Enter);
                inp.BeginFrame(0.032);
                Check(inp.Wheel == 1f && inp.TypedText == "c" && inp.KeyPressed(UIKey.Enter) && !inp.KeyPressed(UIKey.F2), "pending input is cleared after being consumed by a frame");
                inp.Scroll(2f); inp.Char('d'); inp.KeyDown(UIKey.A);   // in-frame (synthetic script style) calls apply immediately
                Check(inp.Wheel == 3f && inp.TypedText == "cd" && inp.KeyPressed(UIKey.A), "in-frame input calls apply to the current frame immediately");
                inp.EndFrame();
            }
            // ---- animation clip undo / redo
            var clipE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "HoverTilt");
            var hover = Scene.Find("Hover Cube");
            if (clipE != null && hover != null)
            {
                SetAnimClip(clipE.Guid, hover);
                Check(AnimClip != null && AnimClip.Bindings.Count >= 2, "clip loaded");
                if (AnimClip != null && AnimClip.Bindings.Count >= 2)
                {
                    float v0 = AnimClip.Bindings[1].Curve.Keys[0].Value;
                    var k = AnimClip.Bindings[1].Curve.Keys[0]; k.Value = v0 + 0.5f; AnimClip.Bindings[1].Curve.Keys[0] = k;
                    MarkAnimDirty(); SaveAnimClip();
                    UndoAction();
                    Check(AnimClip != null && MathF.Abs(AnimClip.Bindings[1].Curve.Keys[0].Value - v0) < 1e-4f, "animation undo restored key");
                    RedoAction();
                    Check(AnimClip != null && MathF.Abs(AnimClip.Bindings[1].Curve.Keys[0].Value - (v0 + 0.5f)) < 1e-4f, "animation redo reapplied key");
                    UndoAction();
                }
            }
        }
        catch (Exception ex) { fails++; Debug.LogError("SELFTEST EXCEPTION: " + ex); }
        Debug.Log(fails == 0 ? "SELFTEST RESULT: PASS" : $"SELFTEST RESULT: FAIL ({fails})");
        return fails;
    }

    static bool RenderSettingsDefaultsOff()
    {
        var d = new RenderSettings();
        return !d.Taa && !d.AutoExposure && !d.Ssr && d.DebugView == 0 && string.IsNullOrEmpty(d.LutGuid);
    }
}
