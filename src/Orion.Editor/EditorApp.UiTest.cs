using Orion.Animation;
using Orion.Assets;
using Orion.Rendering;
using Orion.UI;

namespace Orion.Editor;

/// <summary>
/// End-to-end regression for the editor UX fixes (--ui-test), driven by synthetic mouse / keyboard input through the real frame loop:
///  1. the 3D transform gizmo is clipped to the Scene viewport (never paints over neighbouring panels),
///  2. Play switches to the Game panel and Stop restores the pre-play scene / selection / tab,
///  3. a disabled Mesh Filter removes the object from rendering and picking,
///  4. the toolbar has a working Layers visibility menu and no top-right Layout / Play buttons,
///  5. Tag / Layer editing from the Inspector incl. "Add Tag..." / "Add Layer..." dialogs,
///  6. the professional colour picker edits the colour live (SV square, hue, alpha, presets, numeric fields, hex),
///  7. Unity-style Inspector headers (whole bar folds, Transform folds) and thumbnail asset dropdowns.
/// </summary>
public sealed partial class EditorApp
{
    int _utPhase = -1, _utFrame, _utFails;
    bool _utPsExisted; string _utPsBackup = "";
    string _utTagName = "UiTestTag";
    Vector3 _utBallPos, _utTint0;
    int _utVisBase, _utCollapsedKey, _utTrKey, _utBackspaces;
    float _utMfYBefore;
    string _utColorId = "", _utMatGuid0 = "";
    Rect _utSv, _utHue, _utAlpha, _utHex, _utSlider;
    bool _utStyleFileExisted; string _utStyleBackup = "";
    readonly List<(string path, string text)> _utFileBackups = new();
    string _utTorusGuid = "", _utAnimGuid = "", _utCopperGuid = "";
    float _utTorusExtentX; int _utAnimKeys0, _utGpuErrBase;
    // shader graph test state
    string _utGraphGuid = "", _utGraphMatGuid = "", _utBallChromeMatGuid = "", _utGraphPropName = "";
    int _utGraphN0, _utGraphNodeId = -1, _utGraphNode2 = -1, _utFrameErr0;
    float _utGX0, _utGY0, _utGraphVal0, _utG1X, _utG1Y, _utG2X, _utG2Y;
    readonly List<string> _utTempFiles = new(), _utTempGuids = new();
    // imported glTF robot / skeletal animation test state
    string _utRobotGuid = "", _utRobotIdleGuid = "", _utRobotDanceGuid = "";
    Vector3 _utBoneT0; Quaternion _utBoneQ0;
    UIKey _utKey = UIKey.None; bool _utKeyCtrl, _utKeyShift; int _utKeyStep; Action _utKeyAfter;

    /// <summary>Synthetic key tap (modifiers are applied one frame before the key so UIInput.Ctrl is up to date).</summary>
    void UtKey(UIKey key, bool ctrl, bool shift, Action after)
    {
        _utKey = key; _utKeyCtrl = ctrl; _utKeyShift = shift; _utKeyAfter = after; _utKeyStep = 1;
    }

    bool UtTickKey()
    {
        if (_utKeyStep == 0) return false;
        if (_utKeyStep == 1) { TestHoldCtrl = _utKeyCtrl; TestHoldShift = _utKeyShift; _utKeyStep = 2; return true; }
        if (_utKeyStep == 2) { Input.KeyDown(_utKey); _utKeyStep = 3; return true; }
        Input.KeyUp(_utKey); TestHoldCtrl = false; TestHoldShift = false; _utKeyStep = 0;
        var cb = _utKeyAfter; _utKeyAfter = null;
        cb?.Invoke();
        return true;
    }

    /// <summary>A point inside the graph canvas that is not covered by any drawn node (used to right-click "empty canvas").</summary>
    Vector2 UtGraphEmptyPoint(Rect canvas)
    {
        // prefer the top edges: a node created at the click point extends right/down and must stay inside the canvas
        var pts = new[]
        {
            new Vector2(canvas.x + 10, canvas.y + 10), new Vector2(canvas.xMax - 10, canvas.y + 10),
            new Vector2(canvas.x + 10, canvas.yMax - 90), new Vector2(canvas.xMax - 10, canvas.yMax - 90),
            new Vector2(canvas.x + 10, canvas.center.y), new Vector2(canvas.xMax - 10, canvas.center.y),
            new Vector2(canvas.x + 10, canvas.yMax - 10), new Vector2(canvas.xMax - 10, canvas.yMax - 10),
        };
        bool Free(Vector2 p)
        {
            if (GraphData == null) return true;
            foreach (var n in GraphData.Nodes)
            {
                if (ShaderStages.Normalize(n.Stage) != GraphStage) continue;
                if (Panels.TryGetGraphNodeRect(n.Id, out var r) && r.Expand(14f).Contains(p)) return false;
            }
            return true;
        }
        foreach (var p in pts) if (Free(p)) return p;
        for (int gy = 12; gy >= 0; gy--)
            for (int gx = 16; gx >= 0; gx--)
            {
                var p = new Vector2(canvas.x + 10 + (canvas.width - 20) * gx / 16f, canvas.y + 10 + (canvas.height - 20) * gy / 12f);
                if (Free(p)) return p;
            }
        return canvas.center;
    }

    int UtFrameErrorCount()
    {
        int n = 0;
        foreach (var e in Debug.Entries)
            if (e.Message != null && (e.Message.Contains("Frame error") || e.Message.Contains("Collection was modified"))) n++;
        return n;
    }

    bool RobotTracksResolve(GameObject robot, AnimationClipData clip)
        => robot != null && clip != null && clip.SkeletonTracks.Count > 0 && SkeletalPose.CountResolved(robot.Transform, clip) == clip.SkeletonTracks.Count;

    public void InitUiTest()
    {
        _utPhase = 0; _utFrame = 0; _utFails = 0;
        _gizmoScript = UiTestScript;
        _htBusy = false; _htAfter = null;
        Dock.ResetDefault();
        ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f);
        SceneCollapsed = false; Collapsed.Clear(); HierarchySearch = ""; HiddenLayers.Clear();
        TestHoldAlt = false; TestHoldCtrl = false; TestHoldShift = false;
        try
        {
            _utPsExisted = File.Exists(ProjectSettingsPath);
            if (_utPsExisted) _utPsBackup = File.ReadAllText(ProjectSettingsPath);
            _utStyleFileExisted = File.Exists(StyleSettingsPath);
            if (_utStyleFileExisted) _utStyleBackup = File.ReadAllText(StyleSettingsPath);
        }
        catch { }
        // style tests start from the default look regardless of the user's saved style
        ResetEditorStyle();
        // asset pipeline tests assume default import settings on Bricks: reset them before taking the backups
        try
        {
            var bricks0 = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
            if (bricks0 != null)
            {
                var cur = AssetDatabase.GetTextureSettings(bricks0.Guid);
                var def = new TextureImportSettings();
                if (cur.Hash() != def.Hash()) AssetDatabase.SetTextureSettings(bricks0.Guid, def);
            }
        }
        catch { }
        // asset pipeline tests edit .meta / .anim / .mat files: keep copies and restore them at the end
        _utFileBackups.Clear();
        _utTempFiles.Clear(); _utTempGuids.Clear();
        _utGraphGuid = ""; _utGraphMatGuid = ""; _utGraphNodeId = -1; _utBallChromeMatGuid = ""; _utGraphPropName = "";
        _utGpuErrBase = Gpu.ValidationErrorCount;
        foreach (var rel in new[] { "Assets/Textures/Bricks.png.meta", "Assets/Models/Torus.obj.meta", "Assets/Animations/HeroMotion.anim.meta", "Assets/Animations/HeroMotion.anim", "Assets/Materials/Copper.mat" })
        {
            string full = AssetDatabase.FullFromRel(rel);
            if (File.Exists(full)) _utFileBackups.Add((full, File.ReadAllText(full)));
        }
    }

    void UtCheck(bool cond, string name)
    {
        if (!cond) { _utFails++; Debug.LogError("UITEST FAIL: " + name); }
        else Debug.Log("UITEST ok: " + name);
    }
    void UtNext(int p) { _utPhase = p; _utFrame = 0; }

    void UtRestoreProjectSettings()
    {
        try
        {
            if (_utPsExisted) File.WriteAllText(ProjectSettingsPath, _utPsBackup);
            else if (File.Exists(ProjectSettingsPath)) File.Delete(ProjectSettingsPath);
        }
        catch { }
        LoadTagsAndLayers();
        try
        {
            if (_utStyleFileExisted) File.WriteAllText(StyleSettingsPath, _utStyleBackup);
            else if (File.Exists(StyleSettingsPath)) File.Delete(StyleSettingsPath);
        }
        catch { }
        if (StyleWindowOpen) CloseEditorStyle();
        StyleFontSize = Theme.DefaultFontSize; StyleAccent = Theme.DefaultAccent; StyleSelection = Theme.DefaultSelection;
        LoadEditorStyle();
        // restore asset files touched by the import-settings tests and re-import them
        try
        {
            foreach (var (path, text) in _utFileBackups) if (File.Exists(path)) File.WriteAllText(path, text);
            foreach (var guid in new[] { _utTorusGuid, _utAnimGuid, _utCopperGuid }) if (!string.IsNullOrEmpty(guid)) AssetDatabase.Reimport(guid);
            var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
            if (bricks != null) AssetDatabase.Reimport(bricks.Guid);
        }
        catch { }
        // restore shader graph test changes: scene material, created graph / material assets and editor state
        try
        {
            CloseShaderGraph();
            Dock.Unmaximize();
            var chrome = Scene.Find("Ball Chrome");
            if (chrome != null && !string.IsNullOrEmpty(_utBallChromeMatGuid)) chrome.GetComponent<MeshRenderer>().MaterialGuid = _utBallChromeMatGuid;
            bool removedAny = false;
            foreach (var path in _utTempFiles) { try { if (File.Exists(path)) { File.Delete(path); removedAny = true; } } catch { } }
            foreach (var guid in _utTempGuids)
            {
                try { string tp = AssetDatabase.ThumbnailPath(guid); if (File.Exists(tp)) File.Delete(tp); } catch { }
                try { string ap = AssetDatabase.ArtifactPath(guid, ".tex"); if (File.Exists(ap)) File.Delete(ap); } catch { }
            }
            if (removedAny) AssetDatabase.Refresh();
            if (SelectedAsset != null && AssetDatabase.GetEntry(SelectedAsset.Guid) == null) OpenAssetInspector(null);
            Dock.ResetDefault();
            Input.SetMouse(new Vector2(8, 8));
        }
        catch { }
    }

    /// <summary>True when every draw batch that contains gizmo axis geometry is scissored to the Scene viewport.</summary>
    bool UtGizmoClipped(Rect vp, out string info)
    {
        var dl = DrawList;
        uint red = UIDrawList.Pack(new Color(0xE2 / 255f, 0x52 / 255f, 0x4C / 255f, 1f));
        var redVerts = new HashSet<int>();
        for (int i = 0; i < dl.Verts.Count; i++) if (dl.Verts[i].Color == red) redVerts.Add(i);
        int redBatches = 0, bad = 0; Rect badClip = default;
        foreach (var b in dl.Batches)
        {
            if (b.IndexCount <= 0 || b.Clip.width <= 0.01f || b.Clip.height <= 0.01f) continue;
            bool usesRed = false;
            for (int k = 0; k < b.IndexCount; k++) { int vi = (int)dl.Indices[b.IndexStart + k]; if (redVerts.Contains(vi)) { usesRed = true; break; } }
            if (!usesRed) continue;
            redBatches++;
            var c = b.Clip;
            bool inside = c.x >= vp.x - 1f && c.y >= vp.y - 1f && c.xMax <= vp.xMax + 1f && c.yMax <= vp.yMax + 1f;
            if (!inside) { bad++; badClip = c; }
        }
        info = $"axisBatches={redBatches} unclipped={bad} clip={badClip} vp={vp}";
        return redBatches > 0 && bad == 0;
    }

    /// <summary>Average red / blue channel of a thumbnail PNG (used to verify the thumbnail follows the imported format).</summary>
    static (float r, float b) UtThumbAvgRb(string pngPath)
    {
        try
        {
            var (_, _, rgba) = PngCodec.Decode(File.ReadAllBytes(pngPath));
            long r = 0, b = 0; int n = 0;
            for (int i = 0; i + 3 < rgba.Length; i += 4) { r += rgba[i]; b += rgba[i + 2]; n++; }
            return n > 0 ? (r / (float)n, b / (float)n) : (0f, 0f);
        }
        catch { return (0f, 0f); }
    }

    bool UtPopupDrawsTexture(int textureId)
    {
        if (textureId < 0) return false;
        foreach (var b in Gui.Draw.Batches) if (b.TextureId == textureId && b.Clip.width > 1000f && b.IndexCount > 0) return true;
        return false;
    }

    void UiTestScript(int frame)
    {
        if (HtTickGesture()) return;
        if (UtTickKey()) return;
        _utFrame++;
        switch (_utPhase)
        {
            // ============================================================ 0. setup
            case 0:
                if (_utFrame < 32) break;
                Dock.ResetDefault(); SceneCollapsed = false; Collapsed.Clear(); HierarchySearch = "";
                HiddenLayers.Clear(); ProjectSearch = "";
                Gui.ClosePopup(); Input.SetMouse(new Vector2(8, 8));
                ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f);
                var p0 = Scene.Find("Pillar Left"); if (p0 != null) Select(p0);
                UtNext(1);
                break;

            // ============================================================ 1. gizmo clipped to the Scene viewport
            case 1:
                if (_utFrame < 4) break;
                {
                    var pillar = Scene.Find("Pillar Left");
                    if (pillar == null) { UtCheck(false, "Pillar Left exists"); UtNext(99); break; }
                    // move the camera to the right of the selected object so its gizmo anchor projects ~20px left of the Scene viewport
                    ResetSceneCamera(pillar.Transform.Position, -7f, 0f, 8.5f);
                    SceneCamPan(-399f, 0f);
                    UtNext(2);
                }
                break;
            case 2:
                if (_utFrame < 4) break;
                {
                    bool ok = UtGizmoClipped(SceneViewport, out string info);
                    UtCheck(ok, "transform gizmo of an object at the viewport edge is clipped to the Scene view (" + info + ")");
                    ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f);
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(3);
                }
                break;
            case 3:
                if (_utFrame < 3) break;
                {
                    Collapsed.Clear();
                    var ball = Scene.Find("Physics Ball");
                    if (ball == null) { UtCheck(false, "Physics Ball exists"); UtNext(99); break; }
                    _utBallPos = ball.Transform.Position;
                    Select(ball);
                    Dock.ClosePanel("game"); // Play must open the Game view even when the panel is closed (as in a custom layout)
                    HtClick(new Vector2(_rectToolbar.center.x - 36, _rectToolbar.y + 25), () => { });
                    UtNext(4);
                }
                break;

            // ============================================================ 2. play mode: Game tab + snapshot restore
            case 4:
                if (_utFrame < 3) break;
                UtCheck(Playing, "clicking the centre Play button enters Play Mode");
                UtCheck(Dock.ContainsPanel("game") && Dock.ActiveTabInStackWith("game") == "game" && Dock.TryGetPanelContentRect("game", out _), "entering Play Mode opens and activates the Game panel");
                UtCheck(!Dock.TryGetPanelContentRect("scene", out _), "the Scene panel is no longer the active tab while playing");
                UtNext(5);
                break;
            case 5:
                if (_utFrame < 14) break;
                {
                    UtCheck(GameTextureId >= 0 && GameViewport.width > 60 && GameViewport.height > 60, $"Game view renders while playing (viewport={GameViewport})");
                    var b = Scene.Find("Physics Ball");
                    UtCheck(b != null && Vector3.Distance(b.Transform.Position, _utBallPos) > 0.2f, $"physics runs during Play (ball y {_utBallPos.y:F2} -> {b?.Transform.Position.y:F2})");
                    HtClick(new Vector2(_rectToolbar.center.x - 36, _rectToolbar.y + 25), () => { });
                    UtNext(6);
                }
                break;
            case 6:
                if (_utFrame < 10) break;
                {
                    UtCheck(!Playing, "clicking Play again stops Play Mode");
                    var b = Scene.Find("Physics Ball");
                    UtCheck(b != null && Vector3.Distance(b.Transform.Position, _utBallPos) < 1e-3f, $"stopping Play restores the pre-play scene state (ball back at {_utBallPos})");
                    UtCheck(Dock.ActiveTabInStackWith("scene") == "scene" && Dock.TryGetPanelContentRect("scene", out _), "stopping Play switches back to the Scene tab");
                    UtCheck(SelectedObject != null && SelectedObject.Name == "Physics Ball", $"pre-play selection is restored (sel={SelectedObject?.Name})");
                    Deselect();
                    UtNext(7);
                }
                break;

            // ============================================================ 3. disabled Mesh Filter: no render, no picking
            case 7:
                if (_utFrame < 4) break;
                _utVisBase = SceneResult?.VisibleObjects ?? -1;
                UtCheck(_utVisBase > 5, $"scene baseline visible objects captured ({_utVisBase})");
                Scene.Find("Ball Red Paint").GetComponent<MeshFilter>().Enabled = false;
                UtNext(8);
                break;
            case 8:
                if (_utFrame < 4) break;
                {
                    UtCheck(SceneResult.VisibleObjects == _utVisBase - 1, $"disabling the Mesh Filter removes the object from rendering ({_utVisBase} -> {SceneResult.VisibleObjects})");
                    var ball = Scene.Find("Ball Red Paint");
                    var sp = Panels.ProjectWorldToScreen(this, ball.Transform.Position, out bool vis);
                    UtCheck(vis, "the disabled object still projects into the Scene view");
                    HtClick(sp, () => { });
                    UtNext(9);
                }
                break;
            case 9:
                if (_utFrame < 2) break;
                {
                    // the click passes through the (no longer rendered) ball and may pick whatever lies behind it — never the ball itself
                    UtCheck(SelectedObject == null || SelectedObject.Name != "Ball Red Paint", $"clicking an object with a disabled Mesh Filter does not select it (sel={SelectedObject?.Name})");
                    Deselect();
                    Scene.Find("Ball Red Paint").GetComponent<MeshFilter>().Enabled = true;
                    UtNext(10);
                }
                break;
            case 10:
                if (_utFrame < 4) break;
                {
                    UtCheck(SceneResult.VisibleObjects == _utVisBase, "re-enabling the Mesh Filter brings the object back");
                    var ball = Scene.Find("Ball Red Paint");
                    var sp = Panels.ProjectWorldToScreen(this, ball.Transform.Position, out _);
                    HtClick(sp, () => { });
                    UtNext(11);
                }
                break;
            case 11:
                if (_utFrame < 2) break;
                UtCheck(SelectedObject != null && SelectedObject.Name == "Ball Red Paint", $"clicking the re-enabled object selects it again (sel={SelectedObject?.Name})");
                Deselect();
                UtNext(12);
                break;

            // ============================================================ 4. toolbar: Layers menu works, no Layout / Play on the right
            case 12:
                if (_utFrame < 4) break;
                {
                    HiddenLayers.Clear();
                    Scene.Find("Crate").Layer = 3; // Environment
                    UtNext(13);
                }
                break;
            case 13:
                if (_utFrame < 3) break;
                _utVisBase = SceneResult.VisibleObjects;
                HtClick(new Vector2(_rectToolbar.xMax - 40, _rectToolbar.y + 25), () => { });
                UtNext(14);
                break;
            case 14:
                if (_utFrame < 2) break;
                {
                    UtCheck(!Playing && Gui.PopupOpen && Gui.PopupId == "layers-menu", $"the old top-right Play spot is now the Layers button and opens its menu (popup={Gui.PopupId}, playing={Playing})");
                    if (!Panels.TryGetLayersMenuItemRect("layer:3", out var envRow)) { UtCheck(false, "Layers menu lists layer rows"); UtNext(99); break; }
                    HtClick(envRow.center, () => { });
                    UtNext(15);
                }
                break;
            case 15:
                if (_utFrame < 2) break;
                {
                    UtCheck(HiddenLayers.Contains(3), "clicking a layer row hides that layer");
                    UtCheck(SceneResult.VisibleObjects == _utVisBase - 1, $"objects on a hidden layer are not rendered in the Scene view ({_utVisBase} -> {SceneResult.VisibleObjects})");
                    UtCheck(Gui.PopupOpen, "Layers menu stays open after toggling a layer");
                    if (!Panels.TryGetLayersMenuItemRect("showall", out var showAll)) { UtCheck(false, "Layers menu has Show All"); UtNext(99); break; }
                    HtClick(showAll.center, () => { });
                    UtNext(16);
                }
                break;
            case 16:
                if (_utFrame < 2) break;
                {
                    UtCheck(HiddenLayers.Count == 0 && !Gui.PopupOpen, "Show All clears hidden layers and closes the Layers menu");
                    UtCheck(SceneResult.VisibleObjects == _utVisBase, "all layer objects render again");
                    Scene.Find("Crate").Layer = 0;
                    // old Layout button spot (left of the new gear + Layers buttons) must do nothing now
                    HtClick(new Vector2(_rectToolbar.xMax - 130, _rectToolbar.y + 25), () => { });
                    UtNext(17);
                }
                break;
            case 17:
                if (_utFrame < 2) break;
                UtCheck(!Gui.PopupOpen && !Playing, "the top-right Layout button is gone (its old spot does nothing)");
                UtNext(18);
                break;

            // ============================================================ 5. Tag / Layer editing (+ Add Tag / Add Layer)
            case 18:
                if (_utFrame < 3) break;
                {
                    var hero = Scene.Find("Hero Torus");
                    hero.Tag = "Untagged"; hero.Layer = 0;
                    Select(hero); Input.SetMouse(new Vector2(8, 8));
                    UtNext(19);
                }
                break;
            case 19:
                if (_utFrame < 4) break;
                if (!Gui.TryGetDropdownRect("go-tag", out var dd19)) { UtCheck(false, "Tag dropdown rect available"); UtNext(99); break; }
                HtClick(dd19.center, () => { });
                UtNext(20);
                break;
            case 20:
                if (_utFrame < 2) break;
                UtCheck(Gui.PopupOpen, "clicking the Tag dropdown opens the tag list");
                if (!Gui.TryGetDropdownItemRect("go-tag", 1, out var item20)) { UtCheck(false, "Tag list items drawn"); UtNext(99); break; }
                HtClick(item20.center, () => { });
                UtNext(21);
                break;
            case 21:
                if (_utFrame < 2) break;
                {
                    var hero = Scene.Find("Hero Torus");
                    UtCheck(hero.Tag == "Respawn" && !Gui.PopupOpen, $"picking 'Respawn' edits the object's Tag (tag={hero.Tag})");
                    UtNext(22);
                }
                break;
            case 22:
                if (_utFrame < 4) break;
                UtCheck(Undo.CanUndo, "Tag edit is recorded for Undo");
                UndoAction();
                UtNext(23);
                break;
            case 23:
                if (_utFrame < 6) break;
                {
                    var hero = Scene.Find("Hero Torus");
                    UtCheck(hero != null && hero.Tag == "Untagged", $"Undo restores the previous Tag (tag={hero?.Tag})");
                    Select(hero); Input.SetMouse(new Vector2(8, 8));
                    UtNext(24);
                }
                break;
            case 24:
                if (_utFrame < 4) break;
                if (!Gui.TryGetDropdownRect("go-tag", out var dd24)) { UtCheck(false, "Tag dropdown rect available again"); UtNext(99); break; }
                HtClick(dd24.center, () => { });
                UtNext(25);
                break;
            case 25:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("go-tag", Tags.Count, out var addItem)) { UtCheck(false, "'Add Tag...' item listed at the end of the Tag dropdown"); UtNext(99); break; }
                HtClick(addItem.center, () => { });
                UtNext(26);
                break;
            case 26:
                if (_utFrame < 2) break;
                UtCheck(Gui.PopupOpen && Gui.PopupId == "add-tag", $"'Add Tag...' opens the New Tag dialog (popup={Gui.PopupId})");
                UtCheck(Panels.TryGetAddDialogRects(out _, out _), "New Tag dialog has a name field and Add button");
                UtCheck(Gui.IsEditing && Gui.EditingId == "add-dialog-name", "the tag name field is focused for typing");
                UtNext(27);
                break;
            case 27:
                if (_utFrame < 2) break;
                foreach (char ch in _utTagName) Input.Char(ch);
                UtNext(28);
                break;
            case 28:
                if (_utFrame < 2) break;
                UtCheck(Gui.EditingText == _utTagName, $"typed characters go into the tag name field ('{Gui.EditingText}')");
                Input.KeyDown(UIKey.Enter);
                UtNext(29);
                break;
            case 29:
                if (_utFrame < 3) break;
                Input.KeyUp(UIKey.Enter);
                {
                    var hero = Scene.Find("Hero Torus");
                    UtCheck(Tags.Contains(_utTagName) && hero.Tag == _utTagName && !Gui.PopupOpen, $"Enter creates the tag and assigns it to the object (tag={hero.Tag})");
                    UtCheck(File.Exists(ProjectSettingsPath) && File.ReadAllText(ProjectSettingsPath).Contains(_utTagName), "the new tag is persisted in ProjectSettings.json");
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(30);
                }
                break;
            case 30:
                if (_utFrame < 3) break;
                if (!Gui.TryGetDropdownRect("go-layer", out var dd30)) { UtCheck(false, "Layer dropdown rect available"); UtNext(99); break; }
                HtClick(dd30.center, () => { });
                UtNext(31);
                break;
            case 31:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("go-layer", 2, out var item31)) { UtCheck(false, "Layer list items drawn"); UtNext(99); break; }
                HtClick(item31.center, () => { });
                UtNext(32);
                break;
            case 32:
                if (_utFrame < 2) break;
                UtCheck(Scene.Find("Hero Torus").Layer == 2, $"picking 'Ignore Raycast' sets Layer 2 (layer={Scene.Find("Hero Torus").Layer})");
                if (!Gui.TryGetDropdownRect("go-layer", out var dd32)) { UtCheck(false, "Layer dropdown rect available again"); UtNext(99); break; }
                HtClick(dd32.center, () => { });
                UtNext(33);
                break;
            case 33:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("go-layer", LayerNames.Count, out var addLayer)) { UtCheck(false, "'Add Layer...' item listed at the end of the Layer dropdown"); UtNext(99); break; }
                HtClick(addLayer.center, () => { });
                UtNext(34);
                break;
            case 34:
                if (_utFrame < 2) break;
                UtCheck(Gui.PopupOpen && Gui.PopupId == "add-layer", $"'Add Layer...' opens the New Layer dialog (popup={Gui.PopupId})");
                Input.KeyDown(UIKey.Enter);
                UtNext(35);
                break;
            case 35:
                if (_utFrame < 3) break;
                Input.KeyUp(UIKey.Enter);
                {
                    var hero = Scene.Find("Hero Torus");
                    UtCheck(LayerNames.Count == 6 && hero.Layer == 5 && !Gui.PopupOpen, $"Enter creates layer 5 and assigns it (layers={LayerNames.Count}, layer={hero.Layer})");
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(36);
                }
                break;

            // ============================================================ 6. professional colour picker
            case 36:
                if (_utFrame < 3) break;
                {
                    var pillar = Scene.Find("Pillar Left");
                    Select(pillar); Input.SetMouse(new Vector2(8, 8));
                    UtNext(37);
                }
                break;
            case 37:
                if (_utFrame < 4) break;
                {
                    var mr = Scene.Find("Pillar Left").GetComponent<MeshRenderer>();
                    _utColorId = mr.InstanceId + "/tint";
                    _utTint0 = mr.Tint;
                    if (!Gui.TryGetColorSwatchRect(_utColorId, out var sw)) { UtCheck(false, "Tint colour swatch rect available"); UtNext(99); break; }
                    HtClick(sw.center, () => { });
                    UtNext(38);
                }
                break;
            case 38:
                if (_utFrame < 2) break;
                {
                    UtCheck(Gui.PopupOpen && Gui.PopupId == "color:" + _utColorId, $"clicking the colour swatch opens the colour picker (popup={Gui.PopupId})");
                    bool parts = Gui.TryGetColorPickerPart(_utColorId, "sv", out _utSv) && Gui.TryGetColorPickerPart(_utColorId, "hue", out _utHue)
                        && Gui.TryGetColorPickerPart(_utColorId, "alpha", out _utAlpha) && Gui.TryGetColorPickerPart(_utColorId, "hex", out _utHex)
                        && Gui.TryGetColorPickerPart(_utColorId, "preset:6", out _) && Gui.TryGetColorPickerPart(_utColorId, "r", out _);
                    UtCheck(parts, "colour picker shows SV square, hue bar, alpha bar, hex field, channel fields and presets");
                    if (!parts) { UtNext(99); break; }
                    HtDrag(new Vector2(_utSv.x + _utSv.width * 0.5f, _utSv.y + _utSv.height * 0.5f), new Vector2(_utSv.x + _utSv.width * 0.9f, _utSv.y + _utSv.height * 0.2f), () => { });
                    UtNext(39);
                }
                break;
            case 39:
                if (_utFrame < 2) break;
                {
                    var t = Scene.Find("Pillar Left").GetComponent<MeshRenderer>().Tint;
                    UtCheck(MathF.Abs(t.r - 0.8f) < 0.12f && t.g < 0.25f && t.b < 0.25f, $"dragging in the SV square edits the colour live (tint={t})");
                    UtCheck(t.a > 0.99f, "alpha stays 1 while dragging the SV square");
                    UtCheck(Gui.PopupOpen, "the picker stays open while editing");
                    HtClick(new Vector2(_utHue.center.x, _utHue.y + _utHue.height * 0.34f), () => { });
                    UtNext(40);
                }
                break;
            case 40:
                if (_utFrame < 2) break;
                {
                    var t = Scene.Find("Pillar Left").GetComponent<MeshRenderer>().Tint;
                    UtCheck(t.g > t.r && t.g > t.b && t.g > 0.5f, $"clicking the hue bar changes the hue (tint={t})");
                    HtClick(new Vector2(_utAlpha.x + _utAlpha.width * 0.5f, _utAlpha.center.y), () => { });
                    UtNext(41);
                }
                break;
            case 41:
                if (_utFrame < 2) break;
                {
                    var t = Scene.Find("Pillar Left").GetComponent<MeshRenderer>().Tint;
                    UtCheck(MathF.Abs(t.a - 0.5f) < 0.06f, $"clicking the alpha bar sets alpha (a={t.a:F2})");
                    if (!Gui.TryGetColorPickerPart(_utColorId, "preset:6", out var p6)) { UtCheck(false, "preset swatch available"); UtNext(99); break; }
                    HtClick(p6.center, () => { });
                    UtNext(42);
                }
                break;
            case 42:
                if (_utFrame < 2) break;
                {
                    var t = Scene.Find("Pillar Left").GetComponent<MeshRenderer>().Tint;
                    UtCheck(MathF.Abs(t.r - 0.886f) < 0.02f && MathF.Abs(t.g - 0.322f) < 0.02f && MathF.Abs(t.b - 0.298f) < 0.02f, $"clicking a preset applies that colour (tint={t})");
                    UtCheck(MathF.Abs(t.a - 0.5f) < 0.06f, "the preset keeps the current alpha");
                    if (!Gui.TryGetColorPickerPart(_utColorId, "r", out var rf)) { UtCheck(false, "R channel field available"); UtNext(99); break; }
                    HtDrag(rf.center, new Vector2(rf.center.x - 60, rf.center.y), () => { });
                    UtNext(43);
                }
                break;
            case 43:
                if (_utFrame < 2) break;
                {
                    var t = Scene.Find("Pillar Left").GetComponent<MeshRenderer>().Tint;
                    UtCheck(t.r < 0.886f - 0.08f, $"dragging the R channel field edits the red channel (r={t.r:F2})");
                    HtClick(_utHex.center, () => { });
                    UtNext(44);
                }
                break;
            case 44:
                if (_utFrame < 2) break;
                UtCheck(Gui.IsEditing && Gui.EditingId == "cp-hex:" + _utColorId, "clicking the hex field starts text editing");
                _utBackspaces = 0;
                UtNext(45);
                break;
            case 45:
                if (!Gui.IsEditing) { UtCheck(false, "hex editing ended unexpectedly"); UtNext(99); break; }
                if (Gui.EditingText.Length == 0) { foreach (char ch in "3366CC") Input.Char(ch); UtNext(46); break; }
                if (_utFrame % 2 == 0) Input.KeyDown(UIKey.Backspace); else Input.KeyUp(UIKey.Backspace);
                if (_utFrame > 40) { UtCheck(false, "could not clear the hex field"); UtNext(99); }
                break;
            case 46:
                if (_utFrame < 3) break;
                UtCheck(Gui.EditingText == "3366CC", $"typed characters go into the hex field ('{Gui.EditingText}')");
                Input.KeyDown(UIKey.Enter);
                UtNext(47);
                break;
            case 47:
                if (_utFrame < 3) break;
                Input.KeyUp(UIKey.Enter);
                {
                    var t = Scene.Find("Pillar Left").GetComponent<MeshRenderer>().Tint;
                    UtCheck(MathF.Abs(t.r - 0.2f) < 0.012f && MathF.Abs(t.g - 0.4f) < 0.012f && MathF.Abs(t.b - 0.8f) < 0.012f, $"committing the hex field applies the colour (tint={t})");
                    UtCheck(MathF.Abs(t.a - 0.5f) < 0.06f, "hex edits keep alpha");
                    UtCheck(!Gui.IsEditing, "hex text editing committed");
                    HtClick(new Vector2(100, _rectStatus.y + 10), () => { });
                    UtNext(48);
                }
                break;
            case 48:
                if (_utFrame < 2) break;
                {
                    UtCheck(!Gui.PopupOpen, "clicking outside closes the colour picker");
                    var t = Scene.Find("Pillar Left").GetComponent<MeshRenderer>().Tint;
                    UtCheck(MathF.Abs(t.r - 0.2f) < 0.012f && MathF.Abs(t.b - 0.8f) < 0.012f, "colour edits persist after the picker closes");
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(49);
                }
                break;

            // ============================================================ 7. Unity-style Inspector headers
            case 49:
                if (_utFrame < 4) break;
                {
                    Collapsed.Clear();
                    Select(Scene.Find("Pillar Left")); Input.SetMouse(new Vector2(8, 8));
                    UtNext(50);
                }
                break;
            case 50:
                if (_utFrame < 4) break;
                {
                    var pillar = Scene.Find("Pillar Left");
                    var mr = pillar.GetComponent<MeshRenderer>();
                    _utCollapsedKey = mr.InstanceId;
                    if (!Panels.TryGetInspectorHeaderRect("comp:Mesh Renderer", out var mrh)) { UtCheck(false, "Mesh Renderer header rect available"); UtNext(99); break; }
                    // click the blank right part of the header bar, far away from the title text
                    HtClick(new Vector2(mrh.xMax - 72, mrh.center.y), () => { });
                    UtNext(51);
                }
                break;
            case 51:
                if (_utFrame < 2) break;
                {
                    UtCheck(Collapsed.Contains(_utCollapsedKey), "clicking the blank right side of a component header collapses the component");
                    UtCheck(!Panels.TryGetObjectFieldRect("material", out _), "a collapsed component hides its fields");
                    if (!Panels.TryGetInspectorHeaderRect("comp:Mesh Renderer", out var mrh2)) { UtCheck(false, "collapsed header still drawn"); UtNext(99); break; }
                    HtClick(new Vector2(mrh2.xMax - 72, mrh2.center.y), () => { });
                    UtNext(52);
                }
                break;
            case 52:
                if (_utFrame < 2) break;
                {
                    UtCheck(!Collapsed.Contains(_utCollapsedKey), "clicking the header bar again expands the component");
                    UtCheck(Panels.TryGetObjectFieldRect("material", out _), "expanded component shows its fields again");
                    var pillar = Scene.Find("Pillar Left");
                    _utTrKey = pillar.Transform.InstanceId;
                    if (!Panels.TryGetInspectorHeaderRect("comp:Mesh Filter", out var mfBefore) || !Panels.TryGetInspectorHeaderRect("transform", out var trh)) { UtCheck(false, "Transform / Mesh Filter header rects available"); UtNext(99); break; }
                    _utMfYBefore = mfBefore.y;
                    HtClick(new Vector2(trh.xMax - 60, trh.center.y), () => { });
                    UtNext(53);
                }
                break;
            case 53:
                if (_utFrame < 2) break;
                {
                    UtCheck(Collapsed.Contains(_utTrKey), "clicking the Transform header collapses the Transform component");
                    UtCheck(Panels.TryGetInspectorHeaderRect("comp:Mesh Filter", out var mfAfter) && mfAfter.y <= _utMfYBefore - 50f, $"collapsed Transform hides Position/Rotation/Scale (Mesh Filter moved {_utMfYBefore - mfAfter.y:F0}px up)");
                    if (!Panels.TryGetInspectorHeaderRect("transform", out var trh)) { UtCheck(false, "Transform header still drawn"); UtNext(99); break; }
                    HtClick(new Vector2(trh.x + 14, trh.center.y), () => { });
                    UtNext(54);
                }
                break;
            case 54:
                if (_utFrame < 2) break;
                {
                    UtCheck(!Collapsed.Contains(_utTrKey), "clicking the Transform foldout arrow expands it again");
                    var a = Scene.Find("Ball Red Paint"); var b = Scene.Find("Ball Gold");
                    Input.SetMouse(new Vector2(8, 8));
                    SelectMany(new[] { a, b }, b);
                    UtNext(55);
                }
                break;
            case 55:
                if (_utFrame < 4) break;
                if (!Panels.TryGetInspectorHeaderRect("multi:transform", out var mtr)) { UtCheck(false, "multi-object Transform header available"); UtNext(99); break; }
                HtClick(new Vector2(mtr.xMax - 60, mtr.center.y), () => { });
                UtNext(56);
                break;
            case 56:
                if (_utFrame < 2) break;
                UtCheck(Collapsed.Contains(Panels.MultiTransformKey), "the multi-object Transform section collapses from its header too");
                Select(Scene.Find("Pillar Left")); Input.SetMouse(new Vector2(8, 8));
                Collapsed.Remove(Panels.MultiTransformKey);
                UtNext(57);
                break;

            // ============================================================ 8. asset dropdowns show thumbnails
            case 57:
                if (_utFrame < 4) break;
                {
                    var mr = Scene.Find("Pillar Left").GetComponent<MeshRenderer>();
                    _utMatGuid0 = mr.MaterialGuid;
                    if (!Panels.TryGetObjectFieldRect("material", out var mf)) { UtCheck(false, "Material field rect available"); UtNext(99); break; }
                    HtClick(mf.center, () => { });
                    UtNext(58);
                }
                break;
            case 58:
                if (_utFrame < 2) break;
                {
                    UtCheck(Gui.PopupOpen, "the Material asset dropdown opens");
                    bool hasRow = Panels.TryGetAssetPickerItemRect("material", "Gold", out var goldRow);
                    bool hasThumb = Panels.TryGetAssetPickerThumbRect("material", "Gold", out var goldThumb);
                    UtCheck(hasRow && hasThumb && goldThumb.width >= 24f && goldThumb.height >= 24f, $"asset dropdown rows reserve a thumbnail preview (thumb={goldThumb})");
                    var goldE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                    int tid = goldE != null ? GetThumbTextureId(goldE) : -1;
                    UtCheck(tid >= 0 && UtPopupDrawsTexture(tid), $"the asset dropdown draws the asset's GPU thumbnail (tex={tid})");
                    if (!hasRow) { UtNext(99); break; }
                    HtClick(goldRow.center, () => { });
                    UtNext(59);
                }
                break;
            case 59:
                if (_utFrame < 3) break;
                {
                    var goldE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                    var mr = Scene.Find("Pillar Left")?.GetComponent<MeshRenderer>();
                    UtCheck(mr != null && mr.MaterialGuid == goldE.Guid && !Gui.PopupOpen, "picking 'Gold' from the thumbnail list assigns the material and closes the dropdown");
                    UtNext(60);
                }
                break;
            case 60:
                if (_utFrame < 4) break;
                UndoAction();
                UtNext(61);
                break;
            case 61:
                if (_utFrame < 6) break;
                {
                    var mr = Scene.Find("Pillar Left")?.GetComponent<MeshRenderer>();
                    UtCheck(mr != null && mr.MaterialGuid == _utMatGuid0, "undo restores the material assigned before the dropdown pick");
                    UtNext(62);
                }
                break;
            case 62:
                if (_utFrame < 3) break;
                {
                    var goldE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                    OpenAssetInspector(goldE); Input.SetMouse(new Vector2(8, 8));
                    UtNext(63);
                }
                break;
            case 63:
                if (_utFrame < 4) break;
                if (!Panels.TryGetObjectFieldRect("pick-albedo", out var albedoField)) { UtCheck(false, "Albedo Map field rect available"); UtNext(99); break; }
                HtClick(albedoField.center, () => { });
                UtNext(64);
                break;
            case 64:
                if (_utFrame < 2) break;
                {
                    UtCheck(Gui.PopupOpen, "the texture dropdown opens");
                    bool rowOk = Panels.TryGetMapPickerItemRect("pick-albedo", 1, out var trow);
                    UtCheck(rowOk && trow.height >= 30f, $"texture dropdown rows are thumbnail-sized (row height={trow.height:F0})");
                    var tex0 = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Texture).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                    int ttid = tex0 != null ? GetThumbTextureId(tex0) : -1;
                    UtCheck(ttid >= 0 && UtPopupDrawsTexture(ttid), $"the texture dropdown draws texture thumbnails (tex={ttid})");
                    UtNext(65);
                }
                break;
            case 65:
                if (_utFrame < 3) break;
                Gui.ClosePopup();
                // cleanup: restore the project tag / layer tables and leave a clean selection
                Collapsed.Clear();
                Select(Scene.Find("Pillar Left"));
                Input.SetMouse(new Vector2(8, 8));
                UtNext(70);
                break;

            // ============================================================ 9. Editor Style settings (font size / accent / selection)
            case 70:
                if (_utFrame < 3) break;
                UtCheck(!StyleWindowOpen, "Editor Style window starts closed");
                if (!Panels.TryGetToolbarSettingsButtonRect(out var gearR)) { UtCheck(false, "toolbar settings gear button available"); UtNext(99); break; }
                HtClick(gearR.center, () => { });
                UtNext(71);
                break;
            case 71:
                if (_utFrame < 2) break;
                {
                    UtCheck(StyleWindowOpen && StyleWindowRect.width > 500 && Panels.TryGetStylePart("title", out _), $"clicking the toolbar gear opens the Editor Style window (rect={StyleWindowRect})");
                    bool parts = Panels.TryGetStylePart("font-slider", out _utSlider) && Panels.TryGetStylePart("font-field", out _) && Panels.TryGetStylePart("accent", out _)
                        && Panels.TryGetStylePart("selection", out _) && Panels.TryGetStylePart("preset:0", out _) && Panels.TryGetStylePart("preset:7", out _)
                        && Panels.TryGetStylePart("reset", out _) && Panels.TryGetStylePart("close-btn", out _);
                    UtCheck(parts, "Editor Style window shows font slider/field, colour fields, accent presets and footer buttons");
                    UtCheck(StyleFontSize == 12 && Gui.ResolveSize(0) == 12 && MathF.Abs(Gui.TextScale - 1f) < 0.001f, "editor starts with the default 12px font");
                    if (!parts) { UtNext(99); break; }
                    HtClick(new Vector2(_utSlider.xMax - 2f, _utSlider.center.y), () => { });
                    UtNext(72);
                }
                break;
            case 72:
                if (_utFrame < 2) break;
                {
                    UtCheck(StyleFontSize == EditorApp.StyleFontMax, $"clicking the right end of the font slider sets the maximum font size (size={StyleFontSize})");
                    UtCheck(Gui.ResolveSize(0) == 16 && Gui.ResolveSize(11) == 15 && Gui.TextScale > 1.3f, $"the font scale is applied to every resolved text size (12->{Gui.ResolveSize(12)}, 11->{Gui.ResolveSize(11)})");
                    HtDrag(new Vector2(_utSlider.x, _utSlider.center.y), new Vector2(_utSlider.x + _utSlider.width * 0.5f, _utSlider.center.y), () => { });
                    UtNext(73);
                }
                break;
            case 73:
                if (_utFrame < 2) break;
                {
                    UtCheck(StyleFontSize == 13 && Gui.ResolveSize(0) == 13, $"dragging the font slider changes the font size live (size={StyleFontSize})");
                    if (!Panels.TryGetStylePart("font-field", out var ff)) { UtCheck(false, "font size field available"); UtNext(99); break; }
                    HtDrag(ff.center, new Vector2(ff.center.x + 30f, ff.center.y), () => { });
                    UtNext(74);
                }
                break;
            case 74:
                if (_utFrame < 2) break;
                {
                    UtCheck(StyleFontSize == 15 && Gui.ResolveSize(0) == 15, $"dragging the font size field edits the size live (size={StyleFontSize})");
                    if (!Panels.TryGetStylePart("preset:4", out var p4)) { UtCheck(false, "accent presets available"); UtNext(99); break; }
                    HtClick(p4.center, () => { });
                    UtNext(75);
                }
                break;
            case 75:
                if (_utFrame < 2) break;
                {
                    var orange = Panels.StyleAccentPreset(4);
                    UtCheck(MathF.Abs(StyleAccent.r - orange.r) < 0.01f && MathF.Abs(StyleAccent.b - orange.b) < 0.01f, "clicking an accent preset changes the accent colour");
                    UtCheck(MathF.Abs(Theme.Accent.r - orange.r) < 0.01f && MathF.Abs(Gui.ColAccent.r - orange.r) < 0.01f, "the new accent is applied live to the theme and widgets");
                    var defSel = Theme.DefaultSelection;
                    UtCheck(MathF.Abs(StyleSelection.r - defSel.r) + MathF.Abs(StyleSelection.g - defSel.g) + MathF.Abs(StyleSelection.b - defSel.b) > 0.05f && MathF.Abs(Theme.Selection.r - StyleSelection.r) < 0.01f, "a matching selection highlight is derived from the accent preset");
                    if (!Gui.TryGetColorSwatchRect("style/accent", out var accSw)) { UtCheck(false, "accent colour swatch available"); UtNext(99); break; }
                    HtClick(accSw.center, () => { });
                    UtNext(76);
                }
                break;
            case 76:
                if (_utFrame < 2) break;
                UtCheck(Gui.PopupOpen && Gui.PopupId == "color:style/accent", $"clicking the accent colour field opens the colour picker (popup={Gui.PopupId})");
                if (!Gui.TryGetColorPickerPart("style/accent", "preset:12", out var blueSw)) { UtCheck(false, "colour picker presets available"); UtNext(99); break; }
                HtClick(blueSw.center, () => { });
                UtNext(77);
                break;
            case 77:
                if (_utFrame < 2) break;
                {
                    var exp = Color.Hex(0x33B5E5);
                    UtCheck(MathF.Abs(StyleAccent.r - exp.r) < 0.02f && MathF.Abs(StyleAccent.b - exp.b) < 0.02f, $"picking a colour in the picker edits the accent colour ({StyleAccent})");
                    UtCheck(MathF.Abs(Theme.Accent.r - exp.r) < 0.02f, "accent edit applies live");
                    HtClick(new Vector2(StyleWindowRect.x + 10f, StyleWindowRect.yMax - 10f), () => { });
                    UtNext(78);
                }
                break;
            case 78:
                if (_utFrame < 2) break;
                {
                    UtCheck(!Gui.PopupOpen, "clicking outside closes the colour picker");
                    if (!Gui.TryGetColorSwatchRect("style/selection", out var selSw)) { UtCheck(false, "selection colour swatch available"); UtNext(99); break; }
                    HtClick(selSw.center, () => { });
                    UtNext(79);
                }
                break;
            case 79:
                if (_utFrame < 2) break;
                UtCheck(Gui.PopupOpen && Gui.PopupId == "color:style/selection", $"clicking the selection colour field opens its picker (popup={Gui.PopupId})");
                if (!Gui.TryGetColorPickerPart("style/selection", "preset:10", out var greenSw)) { UtCheck(false, "selection picker presets available"); UtNext(99); break; }
                HtClick(greenSw.center, () => { });
                UtNext(80);
                break;
            case 80:
                if (_utFrame < 2) break;
                {
                    var g = Color.Hex(0x7BD35E);
                    UtCheck(MathF.Abs(StyleSelection.g - g.g) < 0.02f && MathF.Abs(Theme.Selection.g - g.g) < 0.02f && MathF.Abs(Gui.ColSelection.g - g.g) < 0.02f, $"picking a colour edits the selection highlight and applies it ({StyleSelection})");
                    HtClick(new Vector2(StyleWindowRect.x + 10f, StyleWindowRect.yMax - 10f), () => { });
                    UtNext(81);
                }
                break;
            case 81:
                if (_utFrame < 2) break;
                UtCheck(!Gui.PopupOpen, "selection colour picker closed");
                if (!Panels.TryGetStylePart("reset", out var resetR)) { UtCheck(false, "Reset to Defaults button available"); UtNext(99); break; }
                HtClick(resetR.center, () => { });
                UtNext(82);
                break;
            case 82:
                if (_utFrame < 2) break;
                {
                    UtCheck(StyleFontSize == 12 && Gui.ResolveSize(0) == 12 && MathF.Abs(Gui.TextScale - 1f) < 0.001f, $"Reset restores the default font size (size={StyleFontSize}, scale={Gui.TextScale:F2})");
                    UtCheck(MathF.Abs(StyleAccent.r - Theme.DefaultAccent.r) < 0.001f && MathF.Abs(StyleSelection.r - Theme.DefaultSelection.r) < 0.001f && MathF.Abs(Theme.Accent.r - Theme.DefaultAccent.r) < 0.001f, "Reset restores the default accent and selection colours");
                    SetEditorFontSize(14); ApplyAccentPreset(Panels.StyleAccentPreset(1));
                    SaveEditorStyle(true);
                    string stylePath = Path.Combine(ProjectRoot, "Library", "EditorSettings.json");
                    string json = File.Exists(stylePath) ? File.ReadAllText(stylePath) : "";
                    UtCheck(json.Contains("fontSize") && json.Contains("accent") && json.Contains("selection"), "SaveEditorStyle writes Library/EditorSettings.json");
                    ResetEditorStyle();
                    // missing file -> defaults, saved file -> restores size / colours
                    if (File.Exists(stylePath)) File.Delete(stylePath);
                    LoadEditorStyle();
                    UtCheck(StyleFontSize == 12 && MathF.Abs(StyleAccent.r - Theme.DefaultAccent.r) < 0.001f, "LoadEditorStyle falls back to defaults when no settings file exists");
                    File.WriteAllText(stylePath, json);
                    StyleFontSize = 11; StyleAccent = Theme.DefaultAccent; StyleSelection = Theme.DefaultSelection;
                    LoadEditorStyle();
                    UtCheck(StyleFontSize == 14 && MathF.Abs(StyleAccent.r - Panels.StyleAccentPreset(1).r) < 0.01f && Gui.ResolveSize(0) == 14, $"LoadEditorStyle restores the saved style (size={StyleFontSize}, accent={StyleAccent})");
                    ResetEditorStyle();
                    UtNext(83);
                }
                break;
            case 83:
                if (_utFrame < 2) break;
                if (!Panels.TryGetStylePart("close-btn", out var closeBtn)) { UtCheck(false, "Close button available"); UtNext(99); break; }
                HtClick(closeBtn.center, () => { });
                UtNext(84);
                break;
            case 84:
                if (_utFrame < 2) break;
                UtCheck(!StyleWindowOpen && !Panels.TryGetStylePart("title", out _), "the Close button closes the Editor Style window");
                UtNext(85);
                break;
            // ============================================================ 10. asset pipeline: import settings, backend compression, caching
            case 85:
                if (_utFrame < 3) break;
                {
                    var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
                    string guid = bricks?.Guid ?? "";
                    var art = AssetDatabase.LoadTexInfo(guid);
                    UtCheck(art != null && art.Format == TexFormat.BC1 && art.Srgb && art.MipCount >= 4 && art.Width == 512,
                        $"PNG import builds a cached BC1 texture artifact with a mip chain ({(art == null ? "none" : art.Describe())})");
                    UtCheck(art != null && File.Exists(AssetDatabase.ArtifactPath(guid, ".tex")), "the .tex artifact is cached in Library/Artifacts");
                    string cacheTxt = File.Exists(Path.Combine(ProjectRoot, "Library", "ImportCache.json")) ? File.ReadAllText(Path.Combine(ProjectRoot, "Library", "ImportCache.json")) : "";
                    // System.Text.Json escapes '+' as \u002B, so match the surrounding parts of the key
                    UtCheck(cacheTxt.Contains("vulkan") && cacheTxt.Contains("bc|"), "the import cache key includes the graphics backend compression profile");
                    UtCheck(AssetDatabase.BackendProfile.Contains("BC"), $"backend profile reports BC support ({AssetDatabase.BackendProfile})");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, $"compressed textures upload without WebGPU validation errors ({Gpu.ValidationErrorCount - _utGpuErrBase})");
                    OpenAssetInspector(bricks); Input.SetMouse(new Vector2(8, 8));
                    UtNext(86);
                }
                break;
            case 86:
                if (_utFrame < 4) break;
                {
                    Rect compDd = default;
                    bool ui = Gui.TryGetDropdownRect("tex-type", out _) && Gui.TryGetDropdownRect("tex-compression", out compDd)
                        && Gui.TryGetDropdownRect("tex-maxsize", out _) && Gui.TryGetDropdownRect("tex-wrap", out _) && Gui.TryGetDropdownRect("tex-filter", out _)
                        && Gui.TryGetDropdownRect("tex-aniso", out _) && Gui.TryGetToggleRect("tex-mips", out _) && Gui.TryGetButtonRect("tex-reimport", out _)
                        && Gui.TryGetButtonRect("tex-reset", out _);
                    UtCheck(ui, "Texture inspector exposes editable import settings (type, compression, max size, mips, wrap, filter, anisotropy, reimport, reset)");
                    if (!ui) { UtNext(99); break; }
                    HtClick(compDd.center, () => { });
                    UtNext(87);
                }
                break;
            case 87:
                if (_utFrame < 2) break;
                UtCheck(Gui.PopupOpen && Gui.PopupId == "tex-compression", "compression dropdown opens");
                if (!Gui.TryGetDropdownItemRect("tex-compression", 1, out var noneOpt)) { UtCheck(false, "compression options listed"); UtNext(99); break; }
                HtClick(noneOpt.center, () => { });
                UtNext(88);
                break;
            case 88:
                if (_utFrame < 6) break;
                {
                    var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
                    var art = AssetDatabase.LoadTexInfo(bricks.Guid);
                    UtCheck(art != null && art.Format == TexFormat.RGBA8 && !art.IsCompressed, $"choosing 'None' re-imports the texture as uncompressed RGBA8 ({(art == null ? "none" : art.Describe())})");
                    UtCheck(art != null && art.TotalBytes > 800 * 1024, $"the uncompressed artifact is much larger than the BC one ({art?.TotalBytes} bytes)");
                    UtCheck(AssetDatabase.GetTextureSettings(bricks.Guid).Compression == TextureCompressionMode.None, "import settings are written to the asset .meta file");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, "no validation errors after the BC -> RGBA8 re-import");
                    if (!Gui.TryGetDropdownRect("tex-compression", out var compDd2)) { UtCheck(false, "compression dropdown visible again"); UtNext(99); break; }
                    HtClick(compDd2.center, () => { });
                    UtNext(89);
                }
                break;
            case 89:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("tex-compression", 0, out var autoOpt)) { UtCheck(false, "Automatic compression option listed"); UtNext(99); break; }
                HtClick(autoOpt.center, () => { });
                UtNext(90);
                break;
            case 90:
                if (_utFrame < 6) break;
                {
                    var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
                    var art = AssetDatabase.LoadTexInfo(bricks.Guid);
                    UtCheck(art != null && art.Format == TexFormat.BC1, $"Automatic compression picks BC1 again for the opaque colour texture ({(art == null ? "none" : art.Describe())})");
                    if (!Gui.TryGetDropdownRect("tex-type", out var typeDd2)) { UtCheck(false, "texture type dropdown visible"); UtNext(99); break; }
                    HtClick(typeDd2.center, () => { });
                    UtNext(91);
                }
                break;
            case 91:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("tex-type", 1, out var normalOpt)) { UtCheck(false, "texture type options listed"); UtNext(99); break; }
                HtClick(normalOpt.center, () => { });
                UtNext(92);
                break;
            case 92:
                if (_utFrame < 6) break;
                {
                    var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
                    var art = AssetDatabase.LoadTexInfo(bricks.Guid);
                    UtCheck(art != null && art.Format == TexFormat.BC5 && !art.Srgb, $"switching Texture Type to Normal Map re-imports as linear BC5 ({(art == null ? "none" : art.Describe())})");
                    UtCheck(SceneResult != null && SceneResult.VisibleObjects > 5, "the scene still renders with the re-imported texture");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, "no validation errors after the BC5 upload");
                    UtCheck(UIRenderer.HasValidTexture("thumb:" + bricks.Guid) && GetThumbTextureId(bricks) >= 0, "the re-imported texture keeps a live thumbnail (Project panel / Inspector thumbnails stay visible)");
                    var (nmR, nmB) = UtThumbAvgRb(AssetDatabase.ThumbnailPath(bricks.Guid));
                    UtCheck(nmB > nmR + 10f, $"the thumbnail is regenerated from the imported BC5 normal-map artifact (avg R={nmR:F0}, B={nmB:F0})");
                    if (!Gui.TryGetDropdownRect("tex-maxsize", out var sizeDd)) { UtCheck(false, "max size dropdown visible"); UtNext(99); break; }
                    HtClick(sizeDd.center, () => { });
                    UtNext(93);
                }
                break;
            case 93:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("tex-maxsize", 1, out var size256)) { UtCheck(false, "max size options listed"); UtNext(99); break; }
                HtClick(size256.center, () => { });
                UtNext(94);
                break;
            case 94:
                if (_utFrame < 6) break;
                {
                    var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
                    var art = AssetDatabase.LoadTexInfo(bricks.Guid);
                    UtCheck(art != null && art.Width == 256 && art.Height == 256 && art.SourceWidth == 512, $"Max Size downsamples the imported texture ({(art == null ? "none" : art.Width + "x" + art.Height)}, source {art?.SourceWidth})");
                    if (!Gui.TryGetToggleRect("tex-mips", out var mipsTg)) { UtCheck(false, "mipmap toggle visible"); UtNext(99); break; }
                    HtClick(mipsTg.center, () => { });
                    UtNext(95);
                }
                break;
            case 95:
                if (_utFrame < 6) break;
                {
                    var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
                    var art = AssetDatabase.LoadTexInfo(bricks.Guid);
                    UtCheck(art != null && art.MipCount == 1 && !AssetDatabase.GetTextureSettings(bricks.Guid).GenerateMipmaps, $"disabling Generate Mipmaps re-imports with a single level (mips={art?.MipCount})");
                    if (!Gui.TryGetDropdownRect("tex-filter", out var filterDd)) { UtCheck(false, "filter dropdown visible"); UtNext(99); break; }
                    HtClick(filterDd.center, () => { });
                    UtNext(96);
                }
                break;
            case 96:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("tex-filter", 0, out var pointOpt)) { UtCheck(false, "filter options listed"); UtNext(99); break; }
                HtClick(pointOpt.center, () => { });
                UtNext(97);
                break;
            case 97:
                if (_utFrame < 4) break;
                {
                    var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
                    UtCheck(AssetDatabase.GetTextureSettings(bricks.Guid).Filter == TextureFilterMode.Point, "filter mode selection is saved to the import settings");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, "changing filter/import settings causes no WebGPU errors");
                    // switch the filter to Bilinear as well (used by the Bricks material in the scene): a bilinear sampler
                    // must not request anisotropy > 1, otherwise createSampler fails validation and the scene stops drawing
                    if (!Gui.TryGetDropdownRect("tex-filter", out var filterDd2)) { UtCheck(false, "filter dropdown visible again"); UtNext(99); break; }
                    HtClick(filterDd2.center, () => { });
                    UtNext(970);
                }
                break;
            case 970:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("tex-filter", 1, out var bilOpt)) { UtCheck(false, "bilinear filter option listed"); UtNext(99); break; }
                HtClick(bilOpt.center, () => { });
                UtNext(971);
                break;
            case 971:
                if (_utFrame < 8) break;
                {
                    var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
                    var bs = AssetDatabase.GetTextureSettings(bricks.Guid);
                    UtCheck(bs.Filter == TextureFilterMode.Bilinear, "filter mode can be switched to Bilinear");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, $"Bilinear filtering on a scene material causes no WebGPU validation errors (errors={Gpu.ValidationErrorCount - _utGpuErrBase})");
                    UtCheck(SceneResult?.Final != null && SceneResult.VisibleObjects > 5 && SceneResult.DrawCalls > 5, $"the scene keeps rendering after switching a texture to Bilinear (objects={SceneResult?.VisibleObjects}, draws={SceneResult?.DrawCalls})");
                    if (!Gui.TryGetButtonRect("tex-reset", out var resetBtn)) { UtCheck(false, "Reset button visible"); UtNext(99); break; }
                    HtClick(resetBtn.center, () => { });
                    UtNext(98);
                }
                break;
            case 98:
                if (_utFrame < 6) break;
                {
                    var bricks = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Bricks");
                    var art = AssetDatabase.LoadTexInfo(bricks.Guid);
                    var s = AssetDatabase.GetTextureSettings(bricks.Guid);
                    UtCheck(art != null && art.Format == TexFormat.BC1 && art.Srgb && art.Width == 512 && art.MipCount >= 4 && s.Type == TextureType.Default && s.Compression == TextureCompressionMode.Auto,
                        $"Reset restores the default texture import settings and artifact ({(art == null ? "none" : art.Describe())})");
                    UtCheck(UIRenderer.HasValidTexture("thumb:" + bricks.Guid), "the thumbnail stays valid after repeated re-imports (no black thumbnail)");
                    var (bkR, bkB) = UtThumbAvgRb(AssetDatabase.ThumbnailPath(bricks.Guid));
                    UtCheck(bkR > bkB + 15f, $"after Reset the thumbnail reflects the BC1 colour texture again (avg R={bkR:F0}, B={bkB:F0})");
                    UtCheck(SceneResult != null && Gpu.ValidationErrorCount == _utGpuErrBase, "no validation errors after the texture settings round-trip");

                    // ---- model import settings
                    var torus = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Torus");
                    if (torus == null) { UtCheck(false, "Torus asset found"); UtNext(99); break; }
                    _utTorusGuid = torus.Guid;
                    _utTorusExtentX = AssetDatabase.LoadMesh(torus.Guid).Bounds.extents.x;
                    OpenAssetInspector(torus); Input.SetMouse(new Vector2(8, 8));
                    UtNext(100);
                }
                break;
            case 100:
                if (_utFrame < 4) break;
                {
                    Rect scaleField = default;
                    bool ui = Gui.TryGetDropdownRect("model-normals", out _) && Gui.TryGetToggleRect("model-tangents", out _)
                        && Gui.TryGetButtonRect("model-reimport", out _) && Gui.TryGetButtonRect("model-reset", out _)
                        && Panels.TryGetObjectFieldRect("model-scale", out scaleField);
                    UtCheck(ui, "Model inspector exposes import settings (scale factor, normals, tangents, reimport, reset)");
                    if (!ui) { UtNext(99); break; }
                    HtDrag(scaleField.center, new Vector2(scaleField.center.x - 50f, scaleField.center.y), () => { });
                    UtNext(101);
                }
                break;
            case 101:
                if (_utFrame < 6) break;
                {
                    var s = AssetDatabase.GetModelSettings(_utTorusGuid);
                    var mesh = AssetDatabase.LoadMesh(_utTorusGuid);
                    UtCheck(MathF.Abs(s.Scale - 0.9f) < 0.03f, $"dragging the Scale Factor field changes the import scale (scale={s.Scale:F2})");
                    UtCheck(mesh != null && MathF.Abs(mesh.Bounds.extents.x - _utTorusExtentX * s.Scale) < 0.01f, $"the mesh is re-imported scaled ({_utTorusExtentX:F3} -> {mesh?.Bounds.extents.x:F3})");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, "mesh re-import causes no GPU errors");
                    if (!Gui.TryGetDropdownRect("model-normals", out var normDd)) { UtCheck(false, "normals dropdown visible"); UtNext(99); break; }
                    HtClick(normDd.center, () => { });
                    UtNext(102);
                }
                break;
            case 102:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("model-normals", 1, out var calcOpt)) { UtCheck(false, "normals options listed"); UtNext(99); break; }
                HtClick(calcOpt.center, () => { });
                UtNext(103);
                break;
            case 103:
                if (_utFrame < 6) break;
                {
                    UtCheck(AssetDatabase.GetModelSettings(_utTorusGuid).Normals == ModelNormalMode.Calculate, "choosing 'Calculate' re-imports the model with recalculated normals");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, "no errors after normal recalculation");
                    if (!Gui.TryGetButtonRect("model-reset", out var mReset)) { UtCheck(false, "model Reset button visible"); UtNext(99); break; }
                    HtClick(mReset.center, () => { });
                    UtNext(104);
                }
                break;
            case 104:
                if (_utFrame < 6) break;
                {
                    var mesh = AssetDatabase.LoadMesh(_utTorusGuid);
                    var s = AssetDatabase.GetModelSettings(_utTorusGuid);
                    UtCheck(mesh != null && MathF.Abs(mesh.Bounds.extents.x - _utTorusExtentX) < 1e-3f && MathF.Abs(s.Scale - 1f) < 1e-4f && s.Normals == ModelNormalMode.Import,
                        $"Reset restores the default model import and mesh bounds (extent={mesh?.Bounds.extents.x:F3})");

                    // ---- animation clip import settings
                    var clipE = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "HeroMotion");
                    if (clipE == null) { UtCheck(false, "HeroMotion clip found"); UtNext(99); break; }
                    _utAnimGuid = clipE.Guid;
                    var clip0 = AssetDatabase.LoadClip(_utAnimGuid);
                    _utAnimKeys0 = 0; foreach (var b in clip0.Bindings) _utAnimKeys0 += b.Curve.Keys.Count;
                    OpenAssetInspector(clipE); Input.SetMouse(new Vector2(8, 8));
                    UtNext(105);
                }
                break;
            case 105:
                if (_utFrame < 4) break;
                {
                    Rect resTg = default;
                    bool ui = Gui.TryGetToggleRect("anim-loop", out _) && Gui.TryGetToggleRect("anim-resample", out resTg)
                        && Gui.TryGetButtonRect("anim-apply", out _) && Gui.TryGetButtonRect("anim-reset", out _) && Gui.TryGetButtonRect("anim-open", out _);
                    UtCheck(ui, "AnimationClip inspector exposes import settings (loop time, resample curves, apply, reset, open in editor)");
                    if (!ui) { UtNext(99); break; }
                    HtClick(resTg.center, () => { });
                    UtNext(106);
                }
                break;
            case 106:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownRect("anim-rate", out var rateDd)) { UtCheck(false, "sample rate dropdown appears when resampling is enabled"); UtNext(99); break; }
                HtClick(rateDd.center, () => { });
                UtNext(107);
                break;
            case 107:
                if (_utFrame < 2) break;
                if (!Gui.TryGetDropdownItemRect("anim-rate", 0, out var rate24)) { UtCheck(false, "sample rate options listed"); UtNext(99); break; }
                HtClick(rate24.center, () => { });
                UtNext(108);
                break;
            case 108:
                if (_utFrame < 2) break;
                if (!Gui.TryGetButtonRect("anim-apply", out var applyBtn)) { UtCheck(false, "Apply button visible"); UtNext(99); break; }
                HtClick(applyBtn.center, () => { });
                UtNext(109);
                break;
            case 109:
                if (_utFrame < 6) break;
                {
                    var clip = AssetDatabase.LoadClip(_utAnimGuid);
                    int keys = 0; foreach (var b in clip.Bindings) keys += b.Curve.Keys.Count;
                    var b0 = clip.Bindings.Count > 0 ? clip.Bindings[0] : null;
                    int expect0 = Math.Max(1, (int)MathF.Round(clip.Length * 24f)) + 1;
                    UtCheck(b0 != null && b0.Curve.Keys.Count == expect0 && b0.Curve.Keys[0].Interpolation == KeyInterpolation.Linear && keys > _utAnimKeys0,
                        $"Resample Curves + Apply bakes keys at 24 fps (total keys {_utAnimKeys0} -> {keys}, first binding {b0?.Curve.Keys.Count} keys, expected {expect0})");
                    string metaPath = AssetDatabase.GetEntry(_utAnimGuid).FullPath + ".meta";
                    UtCheck(AssetDatabase.GetAnimationSettings(_utAnimGuid).ResampleCurves && File.Exists(metaPath) && File.ReadAllText(metaPath).Contains("resampleCurves"),
                        "animation import settings are persisted in the clip .meta file");
                    if (!Gui.TryGetButtonRect("anim-reset", out var aReset)) { UtCheck(false, "animation Reset button visible"); UtNext(99); break; }
                    HtClick(aReset.center, () => { });
                    UtNext(110);
                }
                break;
            case 110:
                if (_utFrame < 5) break;
                {
                    var s = AssetDatabase.GetAnimationSettings(_utAnimGuid);
                    UtCheck(!s.ResampleCurves, "animation Reset clears the Resample Curves setting");

                    // ---- Unity-style material editor
                    var copper = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Copper");
                    if (copper == null) { UtCheck(false, "Copper material found"); UtNext(99); break; }
                    _utCopperGuid = copper.Guid;
                    OpenAssetInspector(copper); Input.SetMouse(new Vector2(8, 8));
                    UtNext(111);
                }
                break;
            case 111:
                if (_utFrame < 4) break;
                {
                    Rect rmDd = default;
                    bool mui = Gui.TryGetDropdownRect("mat/shader", out _) && Gui.TryGetDropdownRect("mat/render-mode", out rmDd)
                        && Gui.TryGetToggleRect("mat/double-sided", out _) && Gui.TryGetColorSwatchRect("mat/albedo", out _)
                        && Panels.TryGetObjectFieldRect("pick-albedo", out _) && Panels.TryGetObjectFieldRect("pick-normal", out _) && Panels.TryGetObjectFieldRect("pick-orm", out _);
                    UtCheck(mui, "material editor shows Shader, Rendering Mode, Double Sided, Albedo colour and thumbnail texture slots (albedo / normal / occlusion)");
                    if (!mui) { UtNext(99); break; }
                    HtClick(rmDd.center, () => { });
                    UtNext(112);
                }
                break;
            case 112:
                if (_utFrame < 2) break;
                UtCheck(Gui.PopupOpen && Gui.PopupId == "mat/render-mode", "Rendering Mode dropdown opens (Opaque / Cutout / Transparent)");
                if (!Gui.TryGetDropdownItemRect("mat/render-mode", 1, out var cutoutOpt)) { UtCheck(false, "rendering mode options listed"); UtNext(99); break; }
                HtClick(cutoutOpt.center, () => { });
                UtNext(113);
                break;
            case 113:
                if (_utFrame < 5) break;
                {
                    var m = AssetDatabase.LoadMaterial(_utCopperGuid);
                    UtCheck(m != null && m.RenderingMode == "Cutout", $"picking 'Cutout' changes the material's Rendering Mode (mode={m?.RenderingMode})");
                    string matTxt = File.ReadAllText(AssetDatabase.GetEntry(_utCopperGuid).FullPath);
                    UtCheck(matTxt.Contains("\"renderingMode\": \"Cutout\""), "the rendering mode is saved into the .mat asset");
                    UtCheck(SceneResult != null && SceneResult.DrawCalls > 0 && Gpu.ValidationErrorCount == _utGpuErrBase, "the scene renders with the cutout material and no validation errors");
                    if (!Gui.TryGetToggleRect("mat/double-sided", out var dsTg)) { UtCheck(false, "Double Sided toggle visible"); UtNext(99); break; }
                    HtClick(dsTg.center, () => { });
                    UtNext(114);
                }
                break;
            case 114:
                if (_utFrame < 5) break;
                {
                    var m = AssetDatabase.LoadMaterial(_utCopperGuid);
                    UtCheck(m != null && m.DoubleSided && m.RenderingMode == "Cutout", "Double Sided toggle is saved on the material");
                    UtCheck(SceneResult != null && SceneResult.VisibleObjects > 5 && Gpu.ValidationErrorCount == _utGpuErrBase, "double-sided cutout pipeline renders without validation errors");
                    UtNext(115);
                }
                break;

            // ============================================================ 11. shader graph: authoring, codegen, material + rendering
            case 115:
                if (_utFrame < 4) break;
                {
                    Dock.ResetDefault(); Dock.Unmaximize();
                    var chrome = Scene.Find("Ball Chrome");
                    _utBallChromeMatGuid = chrome?.GetComponent<MeshRenderer>().MaterialGuid ?? "";
                    CreateNewShaderGraph();
                    _utGraphGuid = GraphGuid;
                    var ge = AssetDatabase.GetEntry(_utGraphGuid);
                    if (ge != null)
                    {
                        _utTempFiles.Add(ge.FullPath); _utTempFiles.Add(ge.FullPath + ".meta"); _utTempGuids.Add(ge.Guid);
                    }
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(116);
                }
                break;
            case 116:
                if (_utFrame < 6) break;
                {
                    var ge = AssetDatabase.GetEntry(_utGraphGuid);
                    UtCheck(GraphData != null && ge != null && ge.Kind == AssetKind.Shader && ge.Extension == ".shadergraph" && File.Exists(ge.FullPath),
                        $"CreateNewShaderGraph creates a .shadergraph asset and loads it into the editor ({ge?.RelativePath})");
                    string json0 = ge != null && File.Exists(ge.FullPath) ? File.ReadAllText(ge.FullPath) : "";
                    UtCheck(json0.Contains("\"nodes\"") && json0.Contains("\"_BaseColor\"") && GraphData?.Master != null,
                        "the default graph is saved with a Fragment Output and exposed properties (_BaseColor, _Metallic, _Smoothness, _MainTex)");
                    UtCheck(GraphData.VertexMaster != null && GraphData.Nodes.Count(n => ShaderStages.Normalize(n.Stage) == ShaderStages.Vertex) == 1,
                        "the default graph also contains an (empty) Vertex stage with a Vertex Output node");
                    bool sgDocked = Dock.ContainsPanel("shadergraph") && Dock.ActiveTabInStackWith("shadergraph") == "shadergraph" && Dock.IsVisibleActive("shadergraph") && Dock.Maximized == null;
                    bool sgCompact = Dock.TryGetPanelContentRect("shadergraph", out var sgR) && _rectDock.width > 10 && sgR.width < _rectDock.width - 40f && sgR.height < _rectDock.height - 40f;
                    UtCheck(sgDocked && sgCompact, $"opening a shader graph docks the Shader Graph editor like other panels instead of maximizing it (max={Dock.Maximized})");
                    UtCheck(GraphCompileOk && GraphCompileInfo.Contains("WGSL lines"), $"the graph compiles to WGSL and validates on the GPU ({GraphCompileInfo}, error='{GraphCompileError}')");
                    UtCheck(Panels.TryGetGraphStageRect("fragment", out _) && Panels.TryGetGraphStageRect("vertex", out _), "the toolbar shows Fragment / Vertex stage tabs");
                    UtCheck(!Gui.TryGetButtonRect("sg/add", out _) && !Gui.TryGetButtonRect("sg/delete", out _) && !Gui.TryGetButtonRect("sg/frame", out _) && !Gui.TryGetButtonRect("sg/save", out _)
                        && Gui.TryGetButtonRect("sg/code-toggle", out _), "the redundant Add Node / Delete / Frame / Save toolbar buttons are gone (WGSL preview toggle remains)");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, "no WebGPU validation errors after compiling the graph shader");
                    // the remaining node editing checks need the full-size canvas: maximize the panel explicitly (double-click tab)
                    Dock.Maximize("shadergraph");
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(177);
                }
                break;
            case 177:
                if (_utFrame < 6) break;
                {
                    UtCheck(Panels.TryGetGraphCanvasRect(out _) && Panels.TryGetGraphNodeRect(ShaderGraphData.MasterNodeId, out _), "the Shader Graph editor draws its canvas and the Fragment Output node");
                    _utGraphN0 = GraphData.Nodes.Count;
                    if (!Panels.TryGetGraphCanvasRect(out var cvAdd)) { UtCheck(false, "graph canvas rect available"); UtNext(99); break; }
                    HtRightClick(UtGraphEmptyPoint(cvAdd), () => { });
                    UtNext(117);
                }
                break;
            case 117:
                if (_utFrame < 2) break;
                UtCheck(Gui.PopupOpen && Gui.PopupId == "sg-add-menu", $"right-clicking the empty canvas opens the node menu (popup={Gui.PopupId})");
                if (!Panels.TryGetGraphAddMenuItemRect("const_float", out var ci)) { UtCheck(false, "node menu lists Constant nodes"); UtNext(99); break; }
                HtClick(ci.center, () => { });
                UtNext(118);
                break;
            case 118:
                if (_utFrame < 6) break;
                {
                    var added = GraphData.Nodes.FirstOrDefault(n => n.Type == "const_float");
                    _utGraphNodeId = added?.Id ?? -1;
                    UtCheck(added != null && GraphData.Nodes.Count == _utGraphN0 + 1 && GraphSelectedNode == added.Id, $"picking 'Float' adds a constant node and selects it (nodes {_utGraphN0} -> {GraphData.Nodes.Count})");
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(json.Contains("\"const_float\""), "the added node is auto-saved into the .shadergraph asset");
                    UtCheck(GraphCompileOk && Gpu.ValidationErrorCount == _utGpuErrBase, "the graph still compiles after adding an unconnected node");
                    if (added == null) { UtNext(99); break; }
                    _utGX0 = added.X; _utGY0 = added.Y;
                    if (!Panels.TryGetGraphNodeRect(added.Id, out var nr)) { UtCheck(false, "node rect probe available"); UtNext(99); break; }
                    HtDrag(nr.center, nr.center + new Vector2(72, 48), () => { });
                    UtNext(119);
                }
                break;
            case 119:
                if (_utFrame < 5) break;
                {
                    var node = GraphData.FindNode(_utGraphNodeId);
                    bool moved = node != null && MathF.Abs(node.X - _utGX0) > 40f && MathF.Abs(node.Y - _utGY0) > 24f && MathF.Abs(node.X % 4f) < 0.01f;
                    UtCheck(moved, $"dragging a node on the canvas moves it (x {_utGX0:F0} -> {node?.X:F0}, y {_utGY0:F0} -> {node?.Y:F0})");
                    if (node == null) { UtNext(99); break; }
                    if (!Panels.TryGetGraphPortRect(node.Id, true, 0, out var outPort) || !Panels.TryGetGraphPortRect(ShaderGraphData.MasterNodeId, false, 5, out var inPort))
                    { UtCheck(false, "node output / master input port rects available"); UtNext(99); break; }
                    HtDrag(outPort.center, inPort.center, () => { });
                    UtNext(120);
                }
                break;
            case 120:
                if (_utFrame < 6) break;
                {
                    bool connected = GraphData.Edges.Any(e => e.From == _utGraphNodeId && e.FromPort == 0 && e.To == ShaderGraphData.MasterNodeId && e.ToPort == 5);
                    UtCheck(connected, "dragging from the Float output to the Master Emission input creates a connection");
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(json.Contains("\"toPort\": 5"), "the new connection is saved into the graph asset");
                    var res = ShaderGraphCompiler.Compile(GraphData, ShaderLibrary.GetRaw("GraphPBR") ?? "");
                    UtCheck(res.Ok && res.Wgsl.Contains("mat.custom[") && res.Wgsl.Contains("s.emission ="), $"the compiler emits property reads from mat.custom and wires the Emission output (ok={res.Ok})");
                    UtCheck(GraphSelectedNode == _utGraphNodeId && Panels.TryGetGraphFieldRect("sg/param-value", out var vf), "the selected node shows its parameter editor in the Graph Inspector");
                    var cur = GraphData.FindNode(_utGraphNodeId); _utGraphVal0 = cur?.GetFloat("value", 0.5f) ?? 0.5f;
                    if (cur != null && Panels.TryGetGraphFieldRect("sg/param-value", out var vf2)) HtDrag(vf2.center, vf2.center + new Vector2(45, 0), () => { });
                    UtNext(121);
                }
                break;
            case 121:
                if (_utFrame < 6) break;
                {
                    var cur = GraphData.FindNode(_utGraphNodeId);
                    float nv = cur?.GetFloat("value", 0.5f) ?? 0.5f;
                    UtCheck(MathF.Abs(nv - _utGraphVal0) > 0.15f, $"dragging the Float parameter field edits the node value ({_utGraphVal0:F2} -> {nv:F2})");
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(json.Contains("\"value\""), "the edited node parameter is auto-saved");
                    if (!Panels.TryGetGraphCanvasRect(out var cvDel)) { UtCheck(false, "graph canvas rect available for Delete shortcut"); UtNext(99); break; }
                    Input.SetMouse(UtGraphEmptyPoint(cvDel));
                    UtKey(UIKey.Delete, false, false, () => { });
                    UtNext(122);
                }
                break;
            case 122:
                if (_utFrame < 5) break;
                {
                    UtCheck(GraphData.FindNode(_utGraphNodeId) == null && !GraphData.Edges.Any(e => e.From == _utGraphNodeId || e.To == _utGraphNodeId),
                        "Delete removes the selected node together with its connections");
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(!json.Contains("\"const_float\"") && GraphCompileOk, "deleting the node is saved and the graph compiles again");
                    if (!Gui.TryGetButtonRect("sg/add-prop", out var addProp)) { UtCheck(false, "Add Property button available"); UtNext(99); break; }
                    HtClick(addProp.center, () => { });
                    UtNext(123);
                }
                break;
            case 123:
                if (_utFrame < 5) break;
                {
                    var p = GraphData.FindProperty(GraphSelectedProperty);
                    _utGraphPropName = GraphSelectedProperty;
                    UtCheck(GraphData.Properties.Count == 5 && p != null && p.Type == "Float", $"Add Property exposes a new blackboard property ({_utGraphPropName})");
                    bool fields = Panels.TryGetGraphFieldRect("sg/prop-name", out _) && Panels.TryGetGraphFieldRect("sg/prop-type", out _) && Panels.TryGetGraphFieldRect("sg/prop-float", out var pf);
                    UtCheck(fields, "selecting the property shows Name / Type / Default editors in the sidebar");
                    if (p != null && Panels.TryGetGraphFieldRect("sg/prop-float", out var pf2)) HtDrag(pf2.center, pf2.center + new Vector2(35, 0), () => { });
                    UtNext(124);
                }
                break;
            case 124:
                if (_utFrame < 5) break;
                {
                    var p = GraphData.FindProperty(_utGraphPropName);
                    UtCheck(p != null && MathF.Abs(p.Float - 0.5f) > 0.1f, $"dragging the default value field edits the property default (value={p?.Float:F2})");
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(p != null && json.Contains(_utGraphPropName) && json.Contains("\"float\""), "the new property and its default value are saved in the graph asset");
                    if (!Gui.TryGetButtonRect("sg/prop-delete", out var pdel)) { UtCheck(false, "Delete Property button available"); UtNext(99); break; }
                    HtClick(pdel.center, () => { });
                    UtNext(125);
                }
                break;
            case 125:
                if (_utFrame < 5) break;
                {
                    UtCheck(GraphData.Properties.Count == 4 && GraphData.FindProperty(_utGraphPropName) == null && GraphCompileOk,
                        "Delete Property removes the property and keeps the graph compiling");
                    Dock.Unmaximize();
                    var ge = AssetDatabase.GetEntry(_utGraphGuid);
                    OpenAssetInspector(ge);
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(126);
                }
                break;
            case 126:
                if (_utFrame < 5) break;
                {
                    Rect cmBtn = default;
                    bool ui = Gui.TryGetButtonRect("shader-open", out _) && Gui.TryGetButtonRect("shader-create-mat", out cmBtn);
                    UtCheck(ui, "the Shader asset inspector shows Open Shader Graph and Create Material actions");
                    if (!ui) { UtNext(99); break; }
                    HtClick(cmBtn.center, () => { });
                    UtNext(127);
                }
                break;
            case 127:
                if (_utFrame < 8) break;
                {
                    var me = AssetDatabase.Entries.FirstOrDefault(x => x.Kind == AssetKind.Material && x.Name == "New Shader Graph");
                    _utGraphMatGuid = me?.Guid ?? "";
                    if (me != null) { _utTempFiles.Add(me.FullPath); _utTempFiles.Add(me.FullPath + ".meta"); _utTempGuids.Add(me.Guid); }
                    var m = me != null ? AssetDatabase.LoadMaterial(me.Guid) : null;
                    UtCheck(m != null && m.Shader == _utGraphGuid && SelectedAsset != null && SelectedAsset.Guid == me.Guid,
                        "Create Material makes a .mat asset bound to the shader graph and opens it in the Inspector");
                    bool insp = Gui.TryGetDropdownRect("mat/shader", out _) && Gui.TryGetButtonRect("mat/open-graph", out _)
                        && Gui.TryGetColorSwatchRect("mat/gp/_BaseColor", out _) && Panels.TryGetObjectFieldRect("pick-graph/_MainTex", out _)
                        && Gui.TryGetFloatFieldRect("mat/gp/_Metallic/f", out _);
                    UtCheck(insp, "the material inspector renders the graph's exposed properties (colour, texture slot, float sliders)");
                    var chrome = Scene.Find("Ball Chrome");
                    if (chrome != null && me != null) chrome.GetComponent<MeshRenderer>().MaterialGuid = me.Guid;
                    UtNext(128);
                }
                break;
            case 128:
                if (_utFrame < 8) break;
                {
                    UtCheck(Renderer.IsGraphShaderCompiled(_utGraphGuid) && Renderer.GetGraphShaderError(_utGraphGuid) == "",
                        "the scene renderer compiles the graph module + PBR pipeline variants when a material uses it");
                    UtCheck(SceneResult != null && SceneResult.VisibleObjects > 5 && SceneResult.DrawCalls > 0 && Gpu.ValidationErrorCount == _utGpuErrBase,
                        $"the scene renders the Shader Graph material without validation errors (draws={SceneResult?.DrawCalls})");
                    if (!Gui.TryGetFloatFieldRect("mat/gp/_Metallic/f", out var mf)) { UtCheck(false, "material property float field available"); UtNext(99); break; }
                    HtDrag(mf.center, mf.center + new Vector2(45, 0), () => { });
                    UtNext(129);
                }
                break;
            case 129:
                if (_utFrame < 6) break;
                {
                    var m = AssetDatabase.LoadMaterial(_utGraphMatGuid);
                    bool hasVal = m != null && m.Props.TryGetValue("_Metallic", out var mv) && mv.x > 0.05f;
                    string json = m != null ? File.ReadAllText(AssetDatabase.GetEntry(_utGraphMatGuid).FullPath) : "";
                    UtCheck(hasVal, $"editing an exposed property in the material inspector stores the value in the material (metallic={m?.Props.GetValueOrDefault("_Metallic")})");
                    UtCheck(json.Contains("\"graphProps\"") && json.Contains("\"_Metallic\""), "graph property overrides are saved as graphProps in the .mat file");
                    UtCheck(Renderer.IsGraphShaderCompiled(_utGraphGuid) && Gpu.ValidationErrorCount == _utGpuErrBase, "changing a graph property re-renders without GPU validation errors");
                    if (!Gui.TryGetDropdownRect("mat/shader", out var shDd)) { UtCheck(false, "Shader dropdown available"); UtNext(99); break; }
                    HtClick(shDd.center, () => { });
                    UtNext(130);
                }
                break;
            case 130:
                if (_utFrame < 2) break;
                {
                    UtCheck(Gui.PopupOpen && Gui.PopupId == "mat/shader", "the material's Shader dropdown opens its asset list");
                    int shaderGraphCount = AssetDatabase.Entries.Count(e => e.Kind == AssetKind.Shader);
                    bool listOk = Gui.TryGetDropdownItemRect("mat/shader", 0, out var stdOpt) && Gui.TryGetDropdownItemRect("mat/shader", 1, out var graphOpt)
                        && Gui.TryGetDropdownItemRect("mat/shader", shaderGraphCount, out _) && !Gui.TryGetDropdownItemRect("mat/shader", shaderGraphCount + 1, out _);
                    UtCheck(listOk, $"the Shader dropdown lists Standard plus every Shader Graph asset in the project ({shaderGraphCount} graphs)");
                    if (!listOk) { UtNext(99); break; }
                    HtClick(stdOpt.center, () => { });
                    UtNext(131);
                }
                break;
            case 131:
                if (_utFrame < 5) break;
                {
                    var m = AssetDatabase.LoadMaterial(_utGraphMatGuid);
                    UtCheck(m != null && m.Shader == "Standard" && Gui.TryGetColorSwatchRect("mat/albedo", out _),
                        "switching the material back to Standard shows the built-in Main Maps inspector");
                    if (!Gui.TryGetDropdownRect("mat/shader", out var shDd)) { UtCheck(false, "Shader dropdown available after switching"); UtNext(99); break; }
                    HtClick(shDd.center, () => { });
                    UtNext(132);
                }
                break;
            case 132:
                if (_utFrame < 2) break;
                var orderedGraphs = AssetDatabase.Entries.Where(en => !en.IsFolder && en.Kind == AssetKind.Shader && en.Extension == ".shadergraph").OrderBy(en => en.Name, StringComparer.OrdinalIgnoreCase).ToList();
                int testGraphIdx = orderedGraphs.FindIndex(en => en.Guid == _utGraphGuid);
                if (testGraphIdx < 0 || !Gui.TryGetDropdownItemRect("mat/shader", testGraphIdx + 1, out var graphOpt1)) { UtCheck(false, "graph entry listed again"); UtNext(99); break; }
                HtClick(graphOpt1.center, () => { });
                UtNext(133);
                break;
            case 133:
                if (_utFrame < 6) break;
                {
                    var m = AssetDatabase.LoadMaterial(_utGraphMatGuid);
                    UtCheck(m != null && m.Shader == _utGraphGuid && Gui.TryGetColorSwatchRect("mat/gp/_BaseColor", out _),
                        "switching the material back to the graph restores the exposed property inspector");
                    UtCheck(m != null && m.Props.TryGetValue("_Metallic", out var mv2) && mv2.x > 0.05f, "graph property overrides survive the Standard <-> graph shader round trip");
                    UtCheck(Renderer.IsGraphShaderCompiled(_utGraphGuid) && Gpu.ValidationErrorCount == _utGpuErrBase, "the material recompiles the graph again without validation errors");
                    // break the graph on purpose: a Property node referencing a missing property must fail compilation cleanly
                    var bad = GraphData.AddNode("property", 40, 420); bad.Set("prop", "_DoesNotExist");
                    MarkGraphDirty(); SaveGraphIfDirty();
                    UtNext(134);
                }
                break;
            case 134:
                if (_utFrame < 6) break;
                {
                    UtCheck(!GraphCompileOk && GraphCompileError.Contains("does not exist"), $"the graph editor reports compiler errors ({(GraphCompileError.Length > 60 ? GraphCompileError[..60] + "…" : GraphCompileError)})");
                    UtCheck(SceneResult != null && SceneResult.DrawCalls > 0 && Gpu.ValidationErrorCount == _utGpuErrBase, "a broken graph falls back to Standard rendering without uncaptured WebGPU errors");
                    var bad = GraphData.Nodes.LastOrDefault(n => n.Type == "property" && n.GetString("prop") == "_DoesNotExist");
                    if (bad != null) GraphData.RemoveNode(bad.Id);
                    MarkGraphDirty(); SaveGraphIfDirty();
                    UtNext(135);
                }
                break;
            case 135:
                if (_utFrame < 6) break;
                {
                    UtCheck(GraphCompileOk && Renderer.IsGraphShaderCompiled(_utGraphGuid), "fixing the graph recompiles and re-applies the graph shader");
                    double cw = Undo.CoalesceWindow; Undo.CoalesceWindow = 0;
                    var node = GraphData.Nodes.FirstOrDefault(n => n.Type == "multiply");
                    if (node == null) { Undo.CoalesceWindow = cw; UtCheck(false, "graph has a multiply node to undo"); UtNext(99); break; }
                    _utGraphNodeId = node.Id; _utGX0 = node.X;
                    node.X = _utGX0 + 120f;
                    MarkGraphDirty(); SaveGraphIfDirty();
                    UtCheck(GraphDirty == false && File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath).Contains("\"x\": " + ShaderGraphData.Fmt(MathF.Round((_utGX0 + 120f) / 4f) * 4f)), "moving a node and saving writes the new position to disk");
                    Undo.CoalesceWindow = cw;
                    UndoAction();
                    UtNext(136);
                }
                break;
            case 136:
                if (_utFrame < 4) break;
                {
                    var node = GraphData.FindNode(_utGraphNodeId);
                    UtCheck(node != null && MathF.Abs(node.X - _utGX0) < 0.01f, $"Undo restores the shader graph asset (x {node?.X:F0} == {_utGX0:F0})");
                    UtCheck(GraphCompileOk && Gpu.ValidationErrorCount == _utGpuErrBase, "the undone graph still compiles cleanly");
                    RedoAction();
                    UtNext(137);
                }
                break;
            case 137:
                if (_utFrame < 4) break;
                {
                    var node = GraphData.FindNode(_utGraphNodeId);
                    UtCheck(node != null && MathF.Abs(node.X - (_utGX0 + 120f)) < 0.01f, $"Redo re-applies the shader graph edit (x {node?.X:F0})");
                    UndoAction();
                    UtNext(138);
                }
                break;
            case 138:
                if (_utFrame < 6) break;
                {
                    // the shipped Rim Glow sample graph must compile and validate on the GPU
                    var rimG = AssetDatabase.Entries.FirstOrDefault(x => x.Kind == AssetKind.Shader && x.Name == "Rim Glow");
                    var rimM = AssetDatabase.Entries.FirstOrDefault(x => x.Kind == AssetKind.Material && x.Name == "Rim Glow");
                    var rg = rimG != null ? AssetDatabase.LoadShaderGraph(rimG.Guid) : null;
                    UtCheck(rg != null && rimM != null && AssetDatabase.LoadMaterial(rimM.Guid)?.Shader == rimG.Guid, "the sample 'Rim Glow' shader graph and material are present");
                    string rimErr = rg != null ? Renderer.ValidateShaderGraph(rg) : "missing graph";
                    UtCheck(rg != null && rimErr == "", $"the Rim Glow sample graph validates its WGSL + PBR pipelines on the GPU ({rimErr})");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, "shader graph tests leave no WebGPU validation errors");
                    _utGpuErrBase = Gpu.ValidationErrorCount;
                    UtNext(139);
                }
                break;

            // ============================================================ 12. multi-stage graph, code preview, multi-select / clipboard, double-click regression
            case 139:
                if (_utFrame < 5) break;
                {
                    _utGpuErrBase = Gpu.ValidationErrorCount;
                    var rimM = AssetDatabase.Entries.FirstOrDefault(x => x.Kind == AssetKind.Material && x.Name == "Rim Glow");
                    var chrome = Scene.Find("Ball Chrome");
                    if (rimM != null && chrome != null) chrome.GetComponent<MeshRenderer>().MaterialGuid = rimM.Guid;
                    UtNext(140);
                }
                break;
            case 140:
                if (_utFrame < 8) break;
                {
                    var rimG = AssetDatabase.Entries.FirstOrDefault(x => x.Kind == AssetKind.Shader && x.Name == "Rim Glow");
                    string rg = rimG?.Guid ?? "";
                    UtCheck(rg.Length > 0 && Renderer.IsGraphShaderCompiled(rg) && Renderer.GetGraphShaderError(rg) == "",
                        "the Rim Glow material renders with its compiled vertex + fragment stage shader");
                    UtCheck(SceneResult != null && SceneResult.DrawCalls > 0 && Gpu.ValidationErrorCount == _utGpuErrBase, "rendering the multi-stage sample graph causes no validation errors");
                    var chrome = Scene.Find("Ball Chrome");
                    if (chrome != null) chrome.GetComponent<MeshRenderer>().MaterialGuid = _utBallChromeMatGuid;
                    Dock.ResetDefault(); Dock.Unmaximize();
                    var ge = AssetDatabase.GetEntry(_utGraphGuid);
                    OpenShaderGraph(ge);
                    Dock.Maximize("shadergraph"); // full-size canvas for the geometry-dependent editing checks below
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(141);
                }
                break;
            case 141:
                if (_utFrame < 6) break;
                {
                    UtCheck(GraphGuid == _utGraphGuid && GraphCompileOk, "the test graph reopens and compiles");
                    if (!Gui.TryGetButtonRect("sg/code-toggle", out var codeBtn)) { UtCheck(false, "WGSL preview toggle available"); UtNext(99); break; }
                    HtClick(codeBtn.center, () => { });
                    UtNext(142);
                }
                break;
            case 142:
                if (_utFrame < 5) break;
                {
                    bool hasPane = Panels.TryGetGraphCodeRect(out var codeR) && codeR.height > 50f;
                    UtCheck(GraphShowCode && hasPane, $"the WGSL preview pane opens at the bottom of the editor ({codeR.height:F0}px)");
                    string wgsl = GraphGeneratedWgsl ?? "";
                    UtCheck(wgsl.Contains("fn eval_vertex") && wgsl.Contains("fn eval_graph") && wgsl.Contains("struct GraphSurface") && wgsl.Contains("textureSample("),
                        $"the code preview shows the generated vertex + fragment WGSL ({wgsl.Length} chars)");
                    if (!Gui.TryGetButtonRect("sg/code-toggle", out var codeBtn2)) { UtCheck(false, "WGSL toggle visible again"); UtNext(99); break; }
                    HtClick(codeBtn2.center, () => { });
                    UtNext(143);
                }
                break;
            case 143:
                if (_utFrame < 4) break;
                UtCheck(!GraphShowCode && !Panels.TryGetGraphCodeRect(out _), "clicking the WGSL toggle again closes the code preview pane");
                UtNext(144);
                break;
            case 144:
                if (_utFrame < 4) break;
                {
                    if (!Panels.TryGetGraphStageRect("fragment", out _) || !Panels.TryGetGraphStageRect("vertex", out var vertTab)) { UtCheck(false, "stage tab rects available"); UtNext(99); break; }
                    UtCheck(GraphStage == ShaderStages.Fragment && Panels.TryGetGraphNodeRect(ShaderGraphData.MasterNodeId, out _) && !Panels.TryGetGraphNodeRect(GraphData.VertexMaster.Id, out _),
                        "the Fragment stage shows the Fragment Output graph (Vertex Output hidden)");
                    HtClick(vertTab.center, () => { });
                    UtNext(145);
                }
                break;
            case 145:
                if (_utFrame < 5) break;
                {
                    UtCheck(GraphStage == ShaderStages.Vertex && Panels.TryGetGraphNodeRect(GraphData.VertexMaster.Id, out _) && !Panels.TryGetGraphNodeRect(ShaderGraphData.MasterNodeId, out _),
                        "clicking the Vertex stage tab switches to the vertex graph (Vertex Output shown, Fragment Output hidden)");
                    if (!Panels.TryGetGraphCanvasRect(out var cv)) { UtNext(99); break; }
                    HtRightClick(UtGraphEmptyPoint(cv), () => { });
                    UtNext(146);
                }
                break;
            case 146:
                if (_utFrame < 2) break;
                {
                    bool menu = Gui.PopupOpen && Gui.PopupId == "sg-add-menu";
                    Rect vecItem = default;
                    UtCheck(menu && Panels.TryGetGraphAddMenuItemRect("vertex_position", out _) && Panels.TryGetGraphAddMenuItemRect("const_vec3", out vecItem)
                        && !Panels.TryGetGraphAddMenuItemRect("fresnel", out _) && !Panels.TryGetGraphAddMenuItemRect("world_normal", out _),
                        "the Vertex stage node menu lists vertex inputs and hides fragment-only nodes");
                    if (!menu) { UtNext(99); break; }
                    HtClick(vecItem.center, () => { });
                    UtNext(147);
                }
                break;
            case 147:
                if (_utFrame < 6) break;
                {
                    var vn = GraphData.Nodes.FirstOrDefault(n => n.Type == "const_vec3" && ShaderStages.Normalize(n.Stage) == ShaderStages.Vertex);
                    _utGraphNodeId = vn?.Id ?? -1;
                    UtCheck(vn != null && GraphSelectedNode == vn.Id, "adding a Vector 3 node places it in the Vertex stage and selects it");
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(vn != null && json.Contains("\"const_vec3\"") && json.Contains("\"stage\": \"vertex\""), "the vertex node is saved with its stage in the .shadergraph asset");
                    if (vn == null) { UtNext(99); break; }
                    if (!Panels.TryGetGraphPortRect(vn.Id, true, 0, out var vOut) || !Panels.TryGetGraphPortRect(GraphData.VertexMaster.Id, false, 0, out var vIn)) { UtCheck(false, "vertex port rects available"); UtNext(99); break; }
                    HtDrag(vOut.center, vIn.center, () => { });
                    UtNext(148);
                }
                break;
            case 148:
                if (_utFrame < 6) break;
                {
                    bool conn = GraphData.Edges.Any(e => e.From == _utGraphNodeId && e.FromPort == 0 && e.To == GraphData.VertexMaster.Id && e.ToPort == 0);
                    UtCheck(conn && GraphCompileOk, "dragging from the vertex node output to Vertex Output Position connects and compiles");
                    string wgsl = GraphGeneratedWgsl ?? "";
                    UtCheck(wgsl.Contains("s.position = n") && wgsl.Contains("vec3f(0.5"), "the generated WGSL contains the vertex stage position code (s.position = …)");
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase, "the vertex stage graph passes GPU validation");
                    UtKey(UIKey.Delete, false, false, () => { });
                    UtNext(149);
                }
                break;
            case 149:
                if (_utFrame < 5) break;
                {
                    UtCheck(GraphData.Nodes.All(n => n.Type != "const_vec3") && GraphCompileOk, "Delete removes the vertex node and restores a valid pass-through vertex stage");
                    if (!Panels.TryGetGraphStageRect("fragment", out var fragTab2)) { UtNext(99); break; }
                    HtClick(fragTab2.center, () => { });
                    UtNext(150);
                }
                break;
            case 150:
                if (_utFrame < 5) break;
                {
                    UtCheck(GraphStage == ShaderStages.Fragment && Panels.TryGetGraphNodeRect(ShaderGraphData.MasterNodeId, out _), "switching back to the Fragment stage restores the fragment graph view");
                    var a = AddGraphNode("const_float", 60f, 480f);
                    var b = AddGraphNode("const_float", 220f, 480f);
                    _utGraphNodeId = a?.Id ?? -1; _utGraphNode2 = b?.Id ?? -1;
                    ClearGraphSelection();
                    GraphNeedsFrame = true;
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(151);
                }
                break;
            case 151:
                if (_utFrame < 6) break;
                {
                    if (!Panels.TryGetGraphNodeRect(_utGraphNodeId, out var r1) || !Panels.TryGetGraphNodeRect(_utGraphNode2, out var r2) || !Panels.TryGetGraphCanvasRect(out var cvA))
                    { UtCheck(false, "the two test nodes are drawn in the canvas"); UtNext(99); break; }
                    UtCheck(r1.width > 0 && r2.width > 0 && r1.x < r2.x, "two constant nodes are placed in the fragment canvas for selection tests");
                    float x0 = MathF.Min(r1.x, r2.x) - 10f, y0 = MathF.Min(r1.y, r2.y) - 10f;
                    float x1 = MathF.Max(r1.xMax, r2.xMax) + 10f, y1 = MathF.Max(r1.yMax, r2.yMax) + 10f;
                    Vector2 start = new(MathF.Max(cvA.x + 4f, x0), MathF.Max(cvA.y + 4f, y0));
                    HtDrag(start, new Vector2(MathF.Min(cvA.xMax - 4f, x1), MathF.Min(cvA.yMax - 4f, y1)), () => { });
                    UtNext(152);
                }
                break;
            case 152:
                if (_utFrame < 5) break;
                {
                    UtCheck(GraphSelectedNodes.Count == 2 && GraphSelectedNodes.Contains(_utGraphNodeId) && GraphSelectedNodes.Contains(_utGraphNode2),
                        $"dragging a marquee on empty canvas box-selects the nodes inside it (selected={GraphSelectedNodes.Count})");
                    UtCheck(Gui.TryGetButtonRect("sg/multi-dup", out _) && Gui.TryGetButtonRect("sg/multi-del", out _), "the Graph Inspector shows bulk actions for a multi-selection");
                    var n1 = GraphData.FindNode(_utGraphNodeId); var n2 = GraphData.FindNode(_utGraphNode2);
                    _utG1X = n1?.X ?? 0; _utG1Y = n1?.Y ?? 0; _utG2X = n2?.X ?? 0; _utG2Y = n2?.Y ?? 0;
                    if (!Panels.TryGetGraphNodeRect(_utGraphNodeId, out var r1)) { UtNext(99); break; }
                    HtDrag(r1.center, r1.center + new Vector2(52, 36), () => { });
                    UtNext(153);
                }
                break;
            case 153:
                if (_utFrame < 6) break;
                {
                    var n1 = GraphData.FindNode(_utGraphNodeId); var n2 = GraphData.FindNode(_utGraphNode2);
                    float dx1 = (n1?.X ?? 0) - _utG1X, dy1 = (n1?.Y ?? 0) - _utG1Y, dx2 = (n2?.X ?? 0) - _utG2X, dy2 = (n2?.Y ?? 0) - _utG2Y;
                    UtCheck(n1 != null && n2 != null && MathF.Abs(dx1 - dx2) < 0.01f && MathF.Abs(dy1 - dy2) < 0.01f && (MathF.Abs(dx1) > 20f || MathF.Abs(dy1) > 20f),
                        $"dragging one selected node moves all selected nodes by the same delta (delta=({dx1:F0},{dy1:F0}))");
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(GraphDirty == false && json.Contains("\"const_float\""), "the moved multi-selection is auto-saved");
                    if (!Panels.TryGetGraphCanvasRect(out var cvB)) { UtNext(99); break; }
                    Input.SetMouse(new Vector2(Mathf.Clamp(cvB.center.x + 90, cvB.x + 20, cvB.xMax - 20), Mathf.Clamp(cvB.center.y + 30, cvB.y + 20, cvB.yMax - 20)));
                    UtKey(UIKey.C, true, false, () => { });
                    UtNext(154);
                }
                break;
            case 154:
                if (_utFrame < 3) break;
                {
                    UtCheck(HasGraphClipboard, "Ctrl+C copies the selected nodes to the graph clipboard");
                    _utGraphN0 = GraphData.Nodes.Count;
                    if (!Panels.TryGetGraphCanvasRect(out var cvP)) { UtNext(99); break; }
                    Input.SetMouse(new Vector2(Mathf.Clamp(cvP.center.x + 90, cvP.x + 20, cvP.xMax - 20), Mathf.Clamp(cvP.center.y + 30, cvP.y + 20, cvP.yMax - 20)));
                    UtKey(UIKey.V, true, false, () => { });
                    UtNext(155);
                }
                break;
            case 155:
                if (_utFrame < 6) break;
                {
                    UtCheck(GraphData.Nodes.Count == _utGraphN0 + 2 && GraphSelectedNodes.Count == 2, $"Ctrl+V pastes two copied nodes at the cursor and selects them (nodes {_utGraphN0} -> {GraphData.Nodes.Count})");
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(GraphCompileOk && json.Contains("\"const_float\""), "pasted nodes compile and are auto-saved");
                    _utGraphN0 = GraphData.Nodes.Count;
                    if (!Panels.TryGetGraphCanvasRect(out var cvX)) { UtNext(99); break; }
                    Input.SetMouse(new Vector2(cvX.x + 24, cvX.center.y));
                    UtKey(UIKey.X, true, false, () => { });
                    UtNext(156);
                }
                break;
            case 156:
                if (_utFrame < 6) break;
                {
                    UtCheck(GraphData.Nodes.Count == _utGraphN0 - 2 && HasGraphClipboard, $"Ctrl+X cuts the selected nodes (keeps them in the clipboard, nodes -> {GraphData.Nodes.Count})");
                    SelectGraphNodes(new[] { _utGraphNodeId, _utGraphNode2 }, false);
                    if (!Panels.TryGetGraphCanvasRect(out var cvD)) { UtNext(99); break; }
                    Input.SetMouse(UtGraphEmptyPoint(cvD));
                    _utGraphN0 = GraphData.Nodes.Count;
                    UtKey(UIKey.D, true, false, () => { });
                    UtNext(157);
                }
                break;
            case 157:
                if (_utFrame < 6) break;
                {
                    UtCheck(GraphData.Nodes.Count == _utGraphN0 + 2 && GraphSelectedNodes.Count == 2, $"Ctrl+D duplicates the selected nodes (nodes {_utGraphN0} -> {GraphData.Nodes.Count})");
                    if (!Panels.TryGetGraphCanvasRect(out var cvDel2)) { UtNext(99); break; }
                    Input.SetMouse(UtGraphEmptyPoint(cvDel2));
                    UtKey(UIKey.Delete, false, false, () => { });
                    UtNext(158);
                }
                break;
            case 158:
                if (_utFrame < 6) break;
                {
                    UtCheck(GraphData.Nodes.Count == _utGraphN0 && GraphCompileOk, $"Delete removes all selected duplicated nodes again (nodes -> {GraphData.Nodes.Count})");
                    if (!Panels.TryGetGraphCanvasRect(out var cvA2)) { UtNext(99); break; }
                    Input.SetMouse(UtGraphEmptyPoint(cvA2));
                    UtKey(UIKey.A, true, false, () => { });
                    UtNext(159);
                }
                break;
            case 159:
                if (_utFrame < 4) break;
                {
                    int fragNodes = GraphData.Nodes.Count(n => ShaderStages.Normalize(n.Stage) == ShaderStages.Fragment);
                    UtCheck(GraphSelectedNodes.Count == fragNodes && fragNodes >= 7, $"Ctrl+A selects every node of the active stage ({GraphSelectedNodes.Count}/{fragNodes})");
                    ClearGraphSelection();
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(160);
                }
                break;
            case 160:
                if (_utFrame < 4) break;
                {
                    CloseShaderGraph();
                    Dock.ResetDefault(); Dock.Unmaximize();
                    ProjectFolder = "Assets/Shaders"; ProjectSearch = "";
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(161);
                }
                break;
            case 161:
                if (_utFrame < 6) break;
                {
                    var ge = AssetDatabase.GetEntry(_utGraphGuid);
                    if (ge == null || !Panels.TryGetProjectCellRect(ge, out var cell)) { UtCheck(false, "Project panel cell for the shader graph is drawn"); UtNext(99); break; }
                    _utFrameErr0 = UtFrameErrorCount();
                    HtDoubleClick(cell.center, () => { });
                    UtNext(162);
                }
                break;
            case 162:
                if (_utFrame < 8) break;
                {
                    UtCheck(UtFrameErrorCount() == _utFrameErr0, $"double-clicking a shader graph in the Project panel causes no frame exception (errors before={_utFrameErr0}, now={UtFrameErrorCount()})");
                    bool sgDocked2 = Dock.ContainsPanel("shadergraph") && Dock.ActiveTabInStackWith("shadergraph") == "shadergraph" && Dock.IsVisibleActive("shadergraph") && Dock.Maximized == null;
                    bool sgCompact2 = Dock.TryGetPanelContentRect("shadergraph", out var sgR2) && _rectDock.width > 10 && sgR2.width < _rectDock.width - 40f && sgR2.height < _rectDock.height - 40f;
                    UtCheck(GraphGuid == _utGraphGuid && sgDocked2 && sgCompact2,
                        $"double-clicking a .shadergraph asset opens the Shader Graph editor docked like other panels (not maximized; max={Dock.Maximized})");
                    Dock.ResetDefault(); Dock.Unmaximize();
                    ProjectFolder = "Assets/Animations"; ProjectSearch = "";
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(163);
                }
                break;
            case 163:
                if (_utFrame < 6) break;
                {
                    var clip = AssetDatabase.Entries.FirstOrDefault(x => x.Kind == AssetKind.Animation && x.Name == "HeroMotion");
                    if (clip == null || !Panels.TryGetProjectCellRect(clip, out var cell)) { UtCheck(false, "Project panel cell for HeroMotion is drawn"); UtNext(99); break; }
                    _utAnimGuid = clip.Guid;
                    _utFrameErr0 = UtFrameErrorCount();
                    HtDoubleClick(cell.center, () => { });
                    UtNext(164);
                }
                break;
            case 164:
                if (_utFrame < 8) break;
                {
                    UtCheck(UtFrameErrorCount() == _utFrameErr0, $"double-clicking an animation clip in the Project panel causes no frame exception (errors before={_utFrameErr0}, now={UtFrameErrorCount()})");
                    UtCheck(AnimClipGuid == _utAnimGuid && AnimClip != null, $"double-clicking an animation clip loads it into the Animation editor (clip={AnimClip?.Name})");
                    bool animDocked = Dock.ContainsPanel("animation") && Dock.ActiveTabInStackWith("animation") == "animation" && Dock.IsVisibleActive("animation") && Dock.Maximized == null;
                    bool animCompact = Dock.TryGetPanelContentRect("animation", out var animR0) && _rectDock.width > 10 && animR0.width < _rectDock.width - 40f && animR0.height < _rectDock.height - 40f;
                    UtCheck(animDocked && animCompact,
                        $"double-clicking an animation clip opens the Animation editor docked like other panels (not maximized; max={Dock.Maximized})");
                    Dock.ResetDefault(); Dock.Unmaximize();
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(165);
                }
                break;
            case 165:
                if (_utFrame < 6) break;
                {
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase && SceneResult != null && SceneResult.DrawCalls > 0, "the editor returns to the normal layout and renders cleanly after the double-click tests");
                    UtNext(166);
                }
                break;

            // ============================================================ glTF 2.0 skeletal model + animation import, GPU skinning
            case 166:
                if (_utFrame < 6) break;
                {
                    var me = AssetDatabase.GetEntryByPath("Assets/Models/RobotExpressive/RobotExpressive.glb");
                    var model = me != null ? AssetDatabase.LoadModel(me.Guid) : null;
                    _utRobotGuid = me?.Guid ?? "";
                    UtCheck(me != null && model != null, "the imported RobotExpressive glTF model asset is present and loads (.model artifact)");
                    if (model != null)
                    {
                        UtCheck(model.Mesh.Vertices.Length > 5000 && model.Mesh.SubMeshes.Count == 3,
                            $"glTF geometry is merged into one skinned mesh with material sub-meshes ({model.Mesh.Vertices.Length} verts, {model.Mesh.SubMeshes.Count} sub-meshes)");
                        UtCheck(model.Bones.Count == 74 && model.PaletteCount > 40 && model.PaletteCount <= 128,
                            $"glTF skeleton has {model.Bones.Count} nodes and a {model.PaletteCount}-slot skinning palette");
                        UtCheck(model.Materials.Count == 3 && model.Materials.All(m => m.Name.Length > 0), "glTF materials are converted into embedded PBR materials (Grey / Main / Black)");
                        UtCheck(model.ClipNames.Count == 14, $"all 14 glTF animations are exposed ({string.Join(", ", model.ClipNames)})");
                        bool weightsOk = true, multi = false;
                        int nCheck = Math.Min(model.Mesh.Vertices.Length, 4000);
                        for (int i = 0; i < nCheck && weightsOk; i++)
                        {
                            var v = model.Mesh.Vertices[i];
                            float sum = v.Weights.x + v.Weights.y + v.Weights.z + v.Weights.w;
                            if (MathF.Abs(sum - 1f) > 1e-3f) weightsOk = false;
                            int nz = (v.Weights.x > 1e-4f ? 1 : 0) + (v.Weights.y > 1e-4f ? 1 : 0) + (v.Weights.z > 1e-4f ? 1 : 0) + (v.Weights.w > 1e-4f ? 1 : 0);
                            if (nz > 1) multi = true;
                            if (v.Joints.x < 0 || v.Joints.x >= model.PaletteCount || v.Joints.y < 0 || v.Joints.y >= model.PaletteCount ||
                                v.Joints.z < 0 || v.Joints.z >= model.PaletteCount || v.Joints.w < 0 || v.Joints.w >= model.PaletteCount) weightsOk = false;
                        }
                        UtCheck(weightsOk && multi, "skin weights are normalized, joint indices stay inside the palette and the hands blend several bones");
                        var clipEntries = AssetDatabase.GetGeneratedClips(me.Guid);
                        var idle = clipEntries.FirstOrDefault(c => c.Name == "Idle");
                        var clip = idle != null ? AssetDatabase.LoadClip(idle.Guid) : null;
                        _utRobotIdleGuid = idle?.Guid ?? "";
                        UtCheck(clipEntries.Count == 14 && clip != null && clip.HasSkeletonTracks && clip.SkeletonTracks.Count == 6 && MathF.Abs(clip.Length - 3.333f) < 0.05f,
                            $"14 skeletal .anim assets are extracted next to the model (Idle: {clip?.SkeletonTracks.Count} tracks, {clip?.Length:0.00}s)");
                        var robot = Scene.Find("Robot");
                        var smr = robot?.GetComponent<SkinnedMeshRenderer>();
                        UtCheck(robot != null && smr != null && smr.ModelGuid == me.Guid && robot.GetComponent<Animator>() != null,
                            "SampleScene contains the imported robot with SkinnedMeshRenderer + Animator");
                        var skel = robot?.Transform.Find("Skeleton");
                        UtCheck(skel != null && skel.ChildCount == 1 && skel.GetChild(0).Name == "RootNode" && robot.Transform.Find("Skeleton/RootNode/RobotArmature/Bone/Body") != null,
                            "the bone hierarchy is instantiated under 'Skeleton' (RootNode → RobotArmature → Bone → Body)");
                        UtCheck(clip != null && robot != null && SkeletalPose.CountResolved(robot.Transform, clip) == clip.SkeletonTracks.Count,
                            "every imported bone track resolves to a transform of the instantiated skeleton");
                        UtCheck(File.Exists(AssetDatabase.ThumbnailPath(me.Guid)), "the glTF model gets a rendered asset thumbnail");
                        UtCheck(SceneResult != null && SceneResult.DrawCalls > 0 && Gpu.ValidationErrorCount == _utGpuErrBase,
                            $"GPU skinning renders the robot without WebGPU validation errors (skinned sub-mesh draws={Renderer.LastSkinnedDrawItems})");
                    }
                    UtNext(167);
                }
                break;
            case 167:
                if (_utFrame < 4) break;
                {
                    var robot = Scene.Find("Robot");
                    if (robot != null) Select(robot);
                    var dance = AssetDatabase.GetEntryByPath("Assets/Models/RobotExpressive/Animations/Dance.anim");
                    _utRobotDanceGuid = dance?.Guid ?? "";
                    Dock.ResetDefault(); Dock.Unmaximize();
                    ProjectFolder = "Assets/Models/RobotExpressive/Animations"; ProjectSearch = "";
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(168);
                }
                break;
            case 168:
                if (_utFrame < 6) break;
                {
                    var dance = AssetDatabase.GetEntry(_utRobotDanceGuid);
                    if (dance == null || !Panels.TryGetProjectCellRect(dance, out var cell) || Scene.Find("Robot") == null) { UtCheck(false, "Dance clip cell is drawn in the Project panel"); UtNext(99); break; }
                    _utFrameErr0 = UtFrameErrorCount();
                    HtDoubleClick(cell.center, () => { });
                    UtNext(169);
                }
                break;
            case 169:
                if (_utFrame < 8) break;
                {
                    var robot = Scene.Find("Robot");
                    UtCheck(UtFrameErrorCount() == _utFrameErr0, "double-clicking a skeletal clip causes no frame exception");
                    UtCheck(AnimClipGuid == _utRobotDanceGuid && AnimClip != null && AnimClip.HasSkeletonTracks && AnimationTarget == robot,
                        "double-clicking a skeletal clip opens it in the Animation editor bound to the robot");
                    UtCheck(Dock.IsVisibleActive("animation") && Dock.Maximized == null && Dock.TryGetPanelContentRect("animation", out var animR1) && _rectDock.width > 10 && animR1.width < _rectDock.width - 40f && Gpu.ValidationErrorCount == _utGpuErrBase,
                        "the docked Animation editor draws the skeletal timeline without GPU errors (not maximized)");
                    float len = AnimClip?.Length ?? 0f;
                    var bodyRot = AnimClip?.SkeletonTracks.FirstOrDefault(t => t.Target == SkeletonTrackTarget.Rotation && t.Path.EndsWith("/Body"));
                    var bodyPos = AnimClip?.SkeletonTracks.FirstOrDefault(t => t.Target == SkeletonTrackTarget.Translation && t.Path.EndsWith("/Body"));
                    var bodyT = bodyRot != null ? robot?.Transform.Find("Skeleton/" + bodyRot.Path) : null;
                    var bodyP = bodyPos != null ? robot?.Transform.Find("Skeleton/" + bodyPos.Path) : null;
                    AnimPlaying = false; AnimTime = 0f; SampleAnimation();
                    Quaternion qStart = bodyT?.LocalRotation ?? Quaternion.identity;
                    AnimTime = len * 0.5f; SampleAnimation();
                    float dAngle = Quaternion.Angle(qStart, bodyT?.LocalRotation ?? Quaternion.identity);
                    UtCheck(bodyT != null && dAngle > 8f, $"sampling at t=0 and t={len * 0.5f:0.00}s poses the skeleton (Dance: Body rotated {dAngle:0.0}°)");
                    UtCheck(AnimClip != null && AnimClip.SkeletonTracks.Count == 11 && RobotTracksResolve(robot, AnimClip), "Dance exposes its 11 bone tracks in the skeletal timeline and resolves them all");
                    // translation tracks: Running bobs the Body bone, verify the runtime applies it to the bone transform
                    var runEntry = AssetDatabase.GetEntryByPath("Assets/Models/RobotExpressive/Animations/Running.anim");
                    if (runEntry != null && robot != null)
                    {
                        SetAnimClip(runEntry.Guid, robot);
                        var runClip = AssetDatabase.LoadClip(runEntry.Guid);
                        var runPosTrack = runClip?.SkeletonTracks.FirstOrDefault(t => t.Target == SkeletonTrackTarget.Translation && t.Path.EndsWith("/Foot.L"))
                            ?? runClip?.SkeletonTracks.FirstOrDefault(t => t.Target == SkeletonTrackTarget.Translation);
                        var runFoot = runPosTrack != null ? robot.Transform.Find("Skeleton/" + runPosTrack.Path) : null;
                        AnimTime = 0f; SampleAnimation();
                        Vector3 rp0 = runFoot?.LocalPosition ?? Vector3.zero;
                        AnimTime = (runClip?.Length ?? 1f) * 0.25f; SampleAnimation();
                        float rdp = runFoot != null ? (runFoot.LocalPosition - rp0).magnitude : 0f;
                        UtCheck(runFoot != null && rdp > 0.002f, $"imported translation tracks drive bone local positions (Running: Foot.L moved {rdp * 100f:0.00} local units)");
                        SetAnimClip(_utRobotDanceGuid, robot);
                    }
                    UtCheck(AnimationTarget == robot && AnimClip != null && AnimClip.Name == "Dance" && RobotTracksResolve(robot, AnimClip), "the Animation editor returns to the Dance clip after previewing Running");
                    UtNext(170);
                }
                break;
            case 170:
                if (_utFrame < 4) break;
                {
                    Dock.ResetDefault(); Dock.Unmaximize();
                    OpenAssetInspector(AssetDatabase.GetEntry(_utRobotGuid));
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(171);
                }
                break;
            case 171:
                if (_utFrame < 6) break;
                {
                    UtCheck(SelectedAsset != null && SelectedAsset.Guid == _utRobotGuid && Gui.TryGetButtonRect("model-instantiate", out _),
                        "the glTF model inspector shows skeleton / animation info and an Instantiate button");
                    var before = Scene.FindComponents<SkinnedMeshRenderer>().Count();
                    var extra = InstantiateModelAsset(AssetDatabase.GetEntry(_utRobotGuid));
                    UtCheck(extra != null && extra.GetComponent<SkinnedMeshRenderer>() != null && extra.GetComponent<Animator>() != null && extra.Transform.Find("Skeleton") != null
                        && Scene.FindComponents<SkinnedMeshRenderer>().Count() == before + 1,
                        "InstantiateModelAsset creates a new skinned model instance with skeleton + animator");
                    if (extra != null) Scene.Destroy(extra);
                    UtCheck(Scene.FindComponents<SkinnedMeshRenderer>().Count() == before, "the temporary robot instance is removed again");
                    UtNext(172);
                }
                break;
            case 172:
                if (_utFrame < 4) break;
                {
                    AssetDatabase.Reimport(_utRobotGuid);
                    UtNext(173);
                }
                break;
            case 173:
                if (_utFrame < 14) break;
                {
                    var model = AssetDatabase.LoadModel(_utRobotGuid);
                    var idle = AssetDatabase.GetEntry(_utRobotIdleGuid);
                    var robot = Scene.Find("Robot");
                    UtCheck(model != null && model.Bones.Count == 74 && idle != null && idle.Kind == AssetKind.Animation && AssetDatabase.GetGeneratedClips(_utRobotGuid).Count == 14,
                        "re-importing the glTF keeps deterministic clip GUIDs and regenerates the model artifact");
                    UtCheck(robot != null && SceneResult != null && Renderer.LastSkinnedDrawItems >= 3 && Gpu.ValidationErrorCount == _utGpuErrBase,
                        $"the scene robot still renders with GPU skinning after the re-import (skinned draws={Renderer.LastSkinnedDrawItems})");
                    if (robot != null && idle != null)
                    {
                        SetAnimClip(idle.Guid, robot);
                        AnimTime = 0.5f; SampleAnimation();
                    }
                    UtCheck(AnimationTarget == robot && AnimClip != null && AnimClip.Name == "Idle" && Gpu.ValidationErrorCount == _utGpuErrBase,
                        "switching to the Idle clip binds the skeletal clip to the robot again");
                    UtNext(174);
                }
                break;
            case 174:
                if (_utFrame < 12) break;
                {
                    var robot = Scene.Find("Robot");
                    var head = robot?.Transform.Find("Skeleton/RootNode/RobotArmature/Bone/Body/Hips/Abdomen/Torso/Neck/Head");
                    _utBoneT0 = head?.LocalPosition ?? Vector3.zero;
                    _utBoneQ0 = head?.LocalRotation ?? Quaternion.identity;
                    StartPlay();
                    UtNext(175);
                }
                break;
            case 175:
                if (_utFrame < 75) break;
                {
                    var robot = Scene.Find("Robot");
                    var head = robot?.Transform.Find("Skeleton/RootNode/RobotArmature/Bone/Body/Hips/Abdomen/Torso/Neck/Head");
                    float ang = head != null ? Quaternion.Angle(_utBoneQ0, head.LocalRotation) : 0f;
                    float pos = head != null ? (head.LocalPosition - _utBoneT0).magnitude : 0f;
                    UtCheck(Playing && head != null && (ang > 0.5f || pos > 0.0004f),
                        $"the robot Animator advances the imported Idle clip during Play mode (Head Δangle={ang:0.00}°, Δpos={pos * 100f:0.00} cm)");
                    UtCheck(Renderer.LastSkinnedDrawItems >= 3 && Gpu.ValidationErrorCount == _utGpuErrBase, "the skinned robot keeps rendering while the clip plays");
                    StopPlay();
                    UtNext(176);
                }
                break;
            case 176:
                if (_utFrame < 10) break;
                {
                    var robot = Scene.Find("Robot");
                    UtCheck(!Playing && robot != null && robot.GetComponent<SkinnedMeshRenderer>() != null && robot.Transform.Find("Skeleton/RootNode/RobotArmature/Bone/Body") != null,
                        "stopping Play restores the robot instance (SkinnedMeshRenderer + skeleton hierarchy)");
                    UtCheck(SceneResult != null && SceneResult.DrawCalls > 0 && Gpu.ValidationErrorCount == _utGpuErrBase && UtFrameErrorCount() == _utFrameErr0,
                        "the editor renders cleanly after the skeletal animation tests");
                    UtNext(400);
                }
                break;

            // ============================================================ R2: Shader Graph Light stage + render_mode editor
            case 400:
                if (_utFrame < 4) break;
                {
                    _utFrameErr0 = UtFrameErrorCount();
                    OpenShaderGraph(AssetDatabase.GetEntry(_utGraphGuid));
                    Dock.Maximize("shadergraph");
                    GraphShowCode = true; GraphNeedsFrame = true;
                    ClearGraphSelection();
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(401);
                }
                break;
            case 401:
                if (_utFrame < 8) break;
                {
                    var lm = GraphData.LightMaster;
                    Rect lightTab = default;
                    bool hasTabs = Panels.TryGetGraphStageRect("fragment", out _) && Panels.TryGetGraphStageRect("vertex", out _) && Panels.TryGetGraphStageRect("light", out lightTab);
                    UtCheck(hasTabs, "the Shader Graph toolbar shows three stage tabs: Fragment, Vertex and Light");
                    UtCheck(GraphStage == ShaderStages.Fragment && lm != null && lm.Stage == ShaderStages.Light && !Panels.TryGetGraphNodeRect(lm.Id, out _),
                        "an empty Light Output node exists in the Light stage and is hidden while viewing the Fragment stage");
                    if (!hasTabs) { UtNext(99); break; }
                    ClearGraphSelection();
                    HtClick(lightTab.center, () => { });
                    UtNext(402);
                }
                break;
            case 402:
                if (_utFrame < 8) break;
                {
                    var lm = GraphData.LightMaster;
                    UtCheck(GraphStage == ShaderStages.Light && lm != null && Panels.TryGetGraphNodeRect(lm.Id, out _) && !Panels.TryGetGraphNodeRect(ShaderGraphData.MasterNodeId, out _),
                        "clicking the Light tab shows the Light Output graph (Fragment Output hidden)");
                    if (!Panels.TryGetGraphCanvasRect(out var cvL)) { UtNext(99); break; }
                    HtRightClick(UtGraphEmptyPoint(cvL), () => { });
                    UtNext(403);
                }
                break;
            case 403:
                if (_utFrame < 3) break;
                {
                    bool menu = Gui.PopupOpen && Gui.PopupId == "sg-add-menu";
                    Rect lcItem = default;
                    UtCheck(menu && Panels.TryGetGraphAddMenuItemRect("light_color", out lcItem) && Panels.TryGetGraphAddMenuItemRect("surface_albedo", out _)
                        && Panels.TryGetGraphAddMenuItemRect("dot", out _) && !Panels.TryGetGraphAddMenuItemRect("vertex_position", out _) && !Panels.TryGetGraphAddMenuItemRect("vertex_uv", out _),
                        "the Light stage node menu lists light / surface inputs plus shared math nodes and hides vertex-only nodes");
                    if (!menu) { UtNext(99); break; }
                    HtClick(lcItem.center, () => { });
                    UtNext(404);
                }
                break;
            case 404:
                if (_utFrame < 8) break;
                {
                    var ln = GraphData.Nodes.FirstOrDefault(n => n.Type == "light_color" && ShaderStages.Normalize(n.Stage) == ShaderStages.Light);
                    _utGraphNodeId = ln?.Id ?? -1;
                    UtCheck(ln != null && GraphSelectedNode == ln.Id, "picking 'Light Color' adds a node in the Light stage and selects it");
                    if (ln == null || !Panels.TryGetGraphPortRect(ln.Id, true, 0, out var lOut) || !Panels.TryGetGraphPortRect(GraphData.LightMaster.Id, false, 0, out var lIn)) { UtCheck(false, "light stage port rects available"); UtNext(99); break; }
                    HtDrag(lOut.center, lIn.center, () => { });
                    UtNext(405);
                }
                break;
            case 405:
                if (_utFrame < 8) break;
                {
                    var lm = GraphData.LightMaster;
                    bool conn = GraphData.Edges.Any(e => e.From == _utGraphNodeId && e.FromPort == 0 && e.To == lm.Id && e.ToPort == 0);
                    UtCheck(conn && GraphCompileOk, "dragging Light Color into Light Output Diffuse connects and compiles");
                    string wgsl = GraphGeneratedWgsl ?? "";
                    UtCheck(wgsl.Contains("let lcDiffuseOut: vec3f = lcColor;") && wgsl.Contains("color += (lcDiffuseOut + lcSpecularOut) * lcRadiance;") && wgsl.Contains("lcDefaultSpecular"),
                        "the Light stage compiles into the per-light cluster loop (custom diffuse + built-in specular default)");
                    SaveGraphNow();
                    UtNext(450);
                }
                break;
            case 450:
                if (_utFrame < 12) break;
                {
                    string gv = Renderer.ValidateShaderGraph(GraphData);
                    UtCheck(GraphData.HasCustomLight && gv == "" && Gpu.ValidationErrorCount == _utGpuErrBase,
                        $"the custom-light graph compiles on the GPU (forward + shadow / depth geometry passes) without validation errors (validation='{gv.Replace('\n', ' ')}', gpuErr={Gpu.ValidationErrorCount - _utGpuErrBase})");
                    UtKey(UIKey.Delete, false, false, () => { });
                    UtNext(406);
                }
                break;
            case 406:
                if (_utFrame < 6) break;
                {
                    var lm = GraphData.LightMaster;
                    UtCheck(!GraphData.Edges.Any(e => e.To == lm.Id) && GraphCompileOk, "deleting the Light Color node restores the built-in PBR lighting (empty Light stage)");
                    string wgsl = GraphGeneratedWgsl ?? "";
                    UtCheck(!wgsl.Contains("lcDiffuseOut") && wgsl.Contains("radiance * NdotL * shadow"), "without Light stage connections the generated shader keeps the built-in PBR loop");
                    ClearGraphSelection();
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(407);
                }
                break;
            case 407:
                if (_utFrame < 5) break;
                {
                    ClearGraphSelection();
                    if (!Panels.TryGetGraphFieldRect("sg/rm-unshaded", out var rmRow)) { UtCheck(false, "Render Modes 'Unshaded' checkbox is drawn in the Graph Inspector"); UtNext(99); break; }
                    UtCheck(Panels.TryGetGraphFieldRect("sg/rm-cull", out _) && Panels.TryGetGraphFieldRect("sg/rm-blend", out _) && Panels.TryGetGraphFieldRect("sg/rm-depthdraw", out _)
                        && Panels.TryGetGraphFieldRect("sg/rm-shadows", out _) && Panels.TryGetGraphFieldRect("sg/rm-depthtest", out _),
                        "the Graph Inspector shows Render Modes controls (lighting toggles, culling / blending / depth draw dropdowns)");
                    HtClick(rmRow.center, () => { });
                    UtNext(408);
                }
                break;
            case 408:
                if (_utFrame < 9) break;
                {
                    ClearGraphSelection();
                    UtCheck(GraphData.HasRenderMode(ShaderRenderModes.Unshaded), "clicking the Unshaded checkbox adds the 'unshaded' render_mode");
                    SaveGraphNow();
                    string wgsl = GraphGeneratedWgsl ?? "";
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(wgsl.Contains("const GRAPH_UNSHADED: bool = true;") && wgsl.Contains("if (GRAPH_UNSHADED) { color = albedo; }"),
                        "the unshaded render_mode is compiled into the generated WGSL");
                    UtCheck(json.Contains("\"renderModes\"") && json.Contains("\"unshaded\""), "render_mode keywords are saved to the .shadergraph asset");
                    if (!Panels.TryGetGraphFieldRect("sg/rm-cull", out var cullR)) { UtCheck(false, "Culling dropdown rect available"); UtNext(99); break; }
                    HtClick(cullR.center, () => { });
                    UtNext(409);
                }
                break;
            case 409:
                if (_utFrame < 5) break;
                {
                    Rect cfItem = default;
                    bool dd = Gui.PopupOpen && Gui.PopupId == "sg/rm-cull" && Gui.TryGetDropdownItemRect("sg/rm-cull", 2, out cfItem);
                    UtCheck(dd, "the Culling dropdown opens its popup (Material / Cull Back / Cull Front / Both Faces)");
                    if (!dd) { UtNext(99); break; }
                    HtClick(cfItem.center, () => { });
                    UtNext(410);
                }
                break;
            case 410:
                if (_utFrame < 9) break;
                {
                    UtCheck(GraphData.HasRenderMode(ShaderRenderModes.CullFront) && !GraphData.HasRenderMode(ShaderRenderModes.CullBack), "choosing 'Cull Front' sets render_mode cull_front");
                    var cfg = Orion.Rendering.SceneRenderer.BuildGraphConfig(GraphData, new MaterialData { RenderingMode = "Opaque" });
                    UtCheck(cfg.CullFixed && cfg.Cull == Silk.NET.WebGPU.CullMode.Front && !cfg.ForcedTransparent && cfg.DepthWrite == 0 && !cfg.DepthTestDisabled && cfg.ForceGraphGeometry,
                        "cull_front resolves to a fixed front-face cull + graph geometry pipeline config");
                    SaveGraphNow();
                    UtNext(451);
                }
                break;
            case 451:
                if (_utFrame < 12) break;
                {
                    string gv2 = Renderer.ValidateShaderGraph(GraphData);
                    UtCheck((GraphGeneratedWgsl ?? "").Contains("const GRAPH_UNSHADED: bool = true;") && gv2 == "" && Gpu.ValidationErrorCount == _utGpuErrBase,
                        $"unshaded + cull_front compile together on the GPU (validation='{gv2.Replace('\n', ' ')}', gpuErr={Gpu.ValidationErrorCount - _utGpuErrBase})");
                    ClearGraphSelection();
                    if (!Panels.TryGetGraphFieldRect("sg/rm-unshaded", out var rmRow2)) { UtNext(99); break; }
                    HtClick(rmRow2.center, () => { });
                    UtNext(411);
                }
                break;
            case 411:
                if (_utFrame < 9) break;
                {
                    UtCheck(!GraphData.HasRenderMode(ShaderRenderModes.Unshaded), "clicking the Unshaded checkbox again removes the render_mode");
                    GraphData.SetRenderMode(ShaderRenderModes.CullFront, false);
                    MarkGraphDirty();
                    SaveGraphNow();
                    string wgsl = GraphGeneratedWgsl ?? "";
                    string json = File.ReadAllText(AssetDatabase.GetEntry(_utGraphGuid).FullPath);
                    UtCheck(GraphData.RenderModes.Count == 0 && !json.Contains("renderModes") && !wgsl.Contains("GRAPH_UNSHADED: bool = true") && wgsl.Contains("GRAPH_UNSHADED: bool = false"),
                        "clearing the render modes restores the default lit PBR shader and removes renderModes from the asset");
                    ClearGraphSelection();
                    if (!Panels.TryGetGraphStageRect("fragment", out var fragTabR)) { UtNext(99); break; }
                    HtClick(fragTabR.center, () => { });
                    UtNext(412);
                }
                break;
            case 412:
                if (_utFrame < 8) break;
                {
                    UtCheck(GraphStage == ShaderStages.Fragment && Panels.TryGetGraphNodeRect(ShaderGraphData.MasterNodeId, out _), "switching back to the Fragment stage restores the fragment graph view");
                    CloseShaderGraph();
                    GraphShowCode = false;
                    Dock.ResetDefault(); Dock.Unmaximize();
                    Input.SetMouse(new Vector2(8, 8));
                    UtNext(413);
                }
                break;
            case 413:
                if (_utFrame < 12) break;
                {
                    UtCheck(Gpu.ValidationErrorCount == _utGpuErrBase && SceneResult != null && SceneResult.DrawCalls > 0 && UtFrameErrorCount() == _utFrameErr0,
                        "the editor renders cleanly after the Shader Graph Light stage / render mode tests");
                    UtNext(99);
                }
                break;


            // ============================================================ done
            case 99:
                if (_utFrame < 2) break;
                UtRestoreProjectSettings();
                Debug.Log(_utFails == 0 ? "UITEST RESULT: PASS" : $"UITEST RESULT: FAIL ({_utFails})");
                _window.Close();
                break;
        }
    }
}
