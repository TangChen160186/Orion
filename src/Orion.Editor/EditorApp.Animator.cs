using Orion.Animation;
using Orion.Assets;

namespace Orion.Editor;

/// <summary>Animator Controller editing state + live edit-mode preview (drives the chosen target model's SkeletalRig).</summary>
public sealed partial class EditorApp
{
    public string ControllerGuid { get; private set; } = "";
    public AnimatorControllerData ControllerData { get; private set; }
    public int SelectedControllerState = -1;
    public int SelectedControllerTransition = -1;
    /// <summary>-1 = base layer, otherwise index into ControllerData.Layers.</summary>
    public int SelectedControllerLayer = -1;
    public ControllerLayer ActiveControllerLayer => ControllerData != null && SelectedControllerLayer >= 0 && SelectedControllerLayer < ControllerData.Layers.Count ? ControllerData.Layers[SelectedControllerLayer] : null;
    public List<ControllerState> ActiveControllerStates => ActiveControllerLayer != null ? ActiveControllerLayer.States : (ControllerData != null ? ControllerData.States : new List<ControllerState>());
    public List<ControllerTransition> ActiveControllerTransitions => ActiveControllerLayer != null ? ActiveControllerLayer.Transitions : (ControllerData != null ? ControllerData.Transitions : new List<ControllerTransition>());
    public string ActiveControllerDefaultState
    {
        get => ActiveControllerLayer != null ? ActiveControllerLayer.DefaultState : (ControllerData != null ? ControllerData.DefaultState : "");
        set { if (ActiveControllerLayer != null) ActiveControllerLayer.DefaultState = value ?? ""; else if (ControllerData != null) ControllerData.DefaultState = value ?? ""; }
    }
    public int ActiveFindState(string name) => ActiveControllerLayer != null ? ActiveControllerLayer.FindState(name) : (ControllerData != null ? ControllerData.FindState(name) : -1);
    public ControllerState ActiveAddState(string baseName = "New State") => ActiveControllerLayer != null ? ActiveControllerLayer.AddState(baseName) : ControllerData?.AddState(baseName);
    public bool ActiveRemoveState(string name) => ActiveControllerLayer != null ? ActiveControllerLayer.RemoveState(name) : (ControllerData != null && ControllerData.RemoveState(name));
    public bool ActiveRenameState(string oldName, string newName) => ActiveControllerLayer != null ? ActiveControllerLayer.RenameState(oldName, newName) : (ControllerData != null && ControllerData.RenameState(oldName, newName));
    public ControllerTransition ActiveAddTransition(string from, string to) => ActiveControllerLayer != null ? ActiveControllerLayer.AddTransition(from, to) : ControllerData?.AddTransition(from, to);
    public string ControllerPreviewStateName(int panelLayerIndex)
    {
        var rt = _controllerPreview;
        if (rt == null) return "";
        if (panelLayerIndex < 0) return rt.CurrentStateName;
        if (ControllerData != null && panelLayerIndex < ControllerData.Layers.Count)
        {
            string lname = ControllerData.Layers[panelLayerIndex].Name;
            for (int k = 1; k < rt.LayerCount; k++) if (rt.GetLayerName(k) == lname) return rt.GetLayerCurrentStateName(k);
        }
        return "";
    }
    public void SwitchControllerLayer(int layerIndex)
    {
        SelectedControllerLayer = layerIndex;
        SelectedControllerTransition = -1;
        Panels.SetAnimatorAnySelection(false);
        var states = ActiveControllerStates;
        SelectedControllerState = states.Count > 0 ? 0 : -1;
    }
    public void AddControllerLayer()
    {
        if (ControllerData == null) return;
        var layer = ControllerData.AddLayer("Layer");
        var st = layer.AddState("Idle");
        var clip = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Animation).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (clip != null) st.Motion.ClipGuid = clip.Guid;
        SwitchControllerLayer(ControllerData.Layers.Count - 1);
        SaveController();
    }
    public void RemoveActiveControllerLayer()
    {
        if (ControllerData == null || ActiveControllerLayer == null) return;
        ControllerData.RemoveLayer(ActiveControllerLayer.Name);
        SelectedControllerLayer = -1;
        SelectedControllerTransition = -1;
        var states = ActiveControllerStates;
        SelectedControllerState = states.Count > 0 ? 0 : -1;
        SaveController();
    }
    public bool ControllerPreviewPlaying;
    public GameObject ControllerPreviewTarget { get; private set; }
    public AnimatorControllerRuntime ControllerPreviewRuntime => _controllerPreview;
    public bool ControllerPreviewActive => _controllerPreview != null;

    AnimatorControllerRuntime _controllerPreview;
    AnimatorControllerData _controllerPreviewData;
    Transform _controllerPreviewRoot;
    bool _controllerPreviewDirty = true;
    string _controllerBaselineJson = "";

    public static string ControllerJson(AnimatorControllerData data) => data.ToJson().ToJsonString(IndentOpts);
    readonly Orion.AnimationCore.ModelPose _previewIkModel = new();
    readonly Orion.AnimationCore.LocalPose _previewIkLocal = new();
    float _controllerPreviewDelta;

    public void CreateNewAnimatorController()
    {
        Directory.CreateDirectory(Path.Combine(ProjectRoot, "Assets", "Controllers"));
        string rel = UniqueAssetPath("Assets/Controllers", "New Animator Controller", ".controller");
        var data = new AnimatorControllerData { Name = Path.GetFileNameWithoutExtension(rel) };
        var state = data.AddState("Idle");
        var clip = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Animation);
        if (clip != null) state.Motion.ClipGuid = clip.Guid;
        data.AddParameter(ControllerParameterType.Float, "Speed");
        var entry = AssetDatabase.CreateController(rel, data);
        ProjectFolder = "Assets/Controllers";
        OpenAnimatorController(entry, SelectedObject);
        Debug.Log("Created Animator Controller: " + rel);
    }

    public void OpenAnimatorController(AssetEntry entry, GameObject target = null)
    {
        if (entry == null || entry.Kind != AssetKind.Controller) return;
        var tgt = target != null && !target.IsDestroyed ? target : PickControllerPreviewTarget();
        OpenAssetInspector(entry);
        SetControllerAsset(entry.Guid, tgt);
        Dock.OpenPanel("animator");
        Dock.Activate("animator");
    }

    /// <summary>Loads a controller asset into the Animator panel (without changing the Inspector selection).</summary>
    public void SetControllerAsset(string guid, GameObject target = null)
    {
        ControllerGuid = guid ?? "";
        ControllerData = string.IsNullOrEmpty(ControllerGuid) ? null : AssetDatabase.LoadController(ControllerGuid);
        _controllerBaselineJson = ControllerData != null ? ControllerJson(ControllerData) : "";
        SelectedControllerLayer = -1;
        SelectedControllerState = ControllerData != null && ControllerData.States.Count > 0 ? 0 : -1;
        SelectedControllerTransition = -1;
        Panels.ResetAnimatorSelection();
        ControllerPreviewTarget = target != null && !target.IsDestroyed ? target : PickControllerPreviewTarget();
        ControllerPreviewPlaying = false;
        RebuildControllerPreview();
    }

    public void SetControllerPreviewTarget(GameObject target)
    {
        ControllerPreviewTarget = target;
        ControllerPreviewPlaying = false;
        RebuildControllerPreview();
    }

    /// <summary>Selects a transition in the Animator panel details (index into the controller's transition list).</summary>
    public void SelectControllerTransition(int index, bool anyState)
    {
        SelectedControllerTransition = index;
        Panels.SetAnimatorAnySelection(anyState);
    }

    /// <summary>Persists the controller asset and rebuilds the preview runtime (motion/parameter edits).</summary>
    public void SaveController() => PersistController(true);

    /// <summary>Persists layout-only edits (graph node positions) without rebuilding runtime buffers.</summary>
    public void SaveControllerLayout() => PersistController(false);

    void PersistController(bool rebuildPreview)
    {
        if (ControllerData == null || string.IsNullOrEmpty(ControllerGuid)) return;
        string after = ControllerJson(ControllerData);
        AssetDatabase.SaveController(ControllerGuid, ControllerData);
        if (!string.IsNullOrEmpty(_controllerBaselineJson) && _controllerBaselineJson != after)
        {
            PushAssetUndo(UndoKind.Controller, ControllerGuid, _controllerBaselineJson, after, "Edit Animator Controller");
            _controllerBaselineJson = after;
        }
        else if (string.IsNullOrEmpty(_controllerBaselineJson)) _controllerBaselineJson = after;
        if (rebuildPreview)
        {
            RebuildControllerPreview();
            _controllerPreviewDirty = true;
        }
    }

    /// <summary>Applies an undo/redo JSON snapshot to a controller asset and reloads it when open in the Animator panel.</summary>
    void ApplyControllerUndoJson(string guid, string json)
    {
        AssetDatabase.ReplaceAssetText(guid, json);
        if (ControllerGuid != guid) return;
        ControllerData = AssetDatabase.LoadController(guid);
        _controllerBaselineJson = ControllerData != null ? ControllerJson(ControllerData) : "";
        SelectedControllerTransition = -1;
        Panels.SetAnimatorAnySelection(false);
        if (ControllerData != null)
        {
            if (SelectedControllerLayer >= ControllerData.Layers.Count) SelectedControllerLayer = ControllerData.Layers.Count - 1;
            var states = ActiveControllerStates;
            if (SelectedControllerState >= states.Count) SelectedControllerState = states.Count - 1;
            if (SelectedControllerState < 0 && states.Count > 0) SelectedControllerState = 0;
        }
        RebuildControllerPreview();
    }

    /// <summary>Evaluates a state immediately in edit mode (e.g. clicking a state in the graph pauses playback on that state).</summary>
    public void PreviewControllerState(string stateName)
    {
        if (Playing || ControllerData == null) return;
        if (_controllerPreview == null) RebuildControllerPreview();
        if (_controllerPreview == null) return;
        var activeLayer = ActiveControllerLayer;
        int runtimeLayer = 0;
        if (activeLayer != null)
        {
            for (int k = 1; k < _controllerPreview.LayerCount; k++)
                if (_controllerPreview.GetLayerName(k) == activeLayer.Name) { runtimeLayer = k; break; }
        }
        _controllerPreview.CrossFadeLayer(runtimeLayer, stateName, 0f);
        _controllerPreview.Evaluate();
        ControllerPreviewPlaying = false;
    }

    GameObject PickControllerPreviewTarget()
    {
        if (SelectedObject != null && !SelectedObject.IsDestroyed && SelectedObject.GetComponent<Animator>() != null) return SelectedObject;
        if (Scene != null)
        {
            foreach (var a in Scene.FindComponents<Animator>())
                if (a.GameObject.GetComponent<SkinnedMeshRenderer>() != null && a.GameObject.ActiveInHierarchy) return a.GameObject;
            var smr = Scene.FindComponentOfType<SkinnedMeshRenderer>();
            if (smr != null && !smr.GameObject.IsDestroyed) return smr.GameObject;
            foreach (var a in Scene.FindComponents<Animator>()) if (a.GameObject.ActiveInHierarchy) return a.GameObject;
        }
        return SelectedObject != null && !SelectedObject.IsDestroyed ? SelectedObject : null;
    }

    void RebuildControllerPreview()
    {
        _controllerPreview = null;
        _controllerPreviewData = null;
        _controllerPreviewRoot = null;
        _controllerPreviewDirty = true;
        if (ControllerData == null) return;
        if (ControllerPreviewTarget == null || ControllerPreviewTarget.IsDestroyed) ControllerPreviewTarget = PickControllerPreviewTarget();
        if (ControllerPreviewTarget == null) return;
        var rig = SkeletalRig.Build(ControllerPreviewTarget.Transform);
        if (rig == null || rig.JointCount == 0) return;
        _controllerPreview = new AnimatorControllerRuntime(rig, ControllerData, AssetDatabase.LoadClip) { ApplyRootMotion = false, Playing = true };
        _controllerPreview.AnimationEvent += n => Debug.Log("[Animator] Event: " + n);
        _controllerPreview.StateChanged += (a, b) => Debug.Log($"[Animator] {a} -> {b}");
        _controllerPreview.PostProcessPose = (rig, pose, flags, dt) =>
        {
            if (ControllerPreviewTarget != null) IKConstraintSolver.Apply(ControllerPreviewTarget, rig, pose, flags, _previewIkModel, _previewIkLocal, dt);
        };
        _controllerPreviewData = ControllerData;
        _controllerPreviewRoot = ControllerPreviewTarget.Transform;
    }

    /// <summary>Called every frame from the main loop: drives edit-mode Animator preview (skipped in Play mode).</summary>
    void TickControllerPreview(float dt)
    {
        if (Playing || ControllerData == null) return;
        if (ControllerPreviewTarget == null || ControllerPreviewTarget.IsDestroyed)
        {
            ControllerPreviewTarget = PickControllerPreviewTarget();
            RebuildControllerPreview();
        }
        if (_controllerPreview == null || !ReferenceEquals(_controllerPreviewData, ControllerData)
            || ControllerPreviewTarget == null || !ReferenceEquals(_controllerPreviewRoot, ControllerPreviewTarget.Transform))
        {
            if (ControllerPreviewTarget != null) RebuildControllerPreview();
        }
        if (_controllerPreview == null) return;
        if (!ControllerPreviewPlaying && !_controllerPreviewDirty) return;
        if (AnimPreviewPaused && !ControllerPreviewPlaying) return;
        _controllerPreviewDelta = ControllerPreviewPlaying ? Mathf.Clamp(dt, 0f, 0.05f) : 0f;
        if (ControllerPreviewPlaying) _controllerPreview.Update(dt, true);
        _controllerPreview.Evaluate();
        if (ControllerPreviewTarget != null && _controllerPreview.GetMorphClip(out float morphTime) is { } morphClip)
            MorphTrackApplier.Apply(ControllerPreviewTarget, morphClip, morphTime);
        _controllerPreviewDirty = false;
    }

    void ResetControllerEditorState()
    {
        ControllerGuid = "";
        ControllerData = null;
        _controllerBaselineJson = "";
        SelectedControllerState = -1;
        SelectedControllerTransition = -1;
        SelectedControllerLayer = -1;
        ControllerPreviewTarget = null;
        ControllerPreviewPlaying = false;
        _controllerPreview = null;
        _controllerPreviewData = null;
        _controllerPreviewRoot = null;
        _controllerPreviewDirty = true;
        Panels.ResetAnimatorSelection();
    }

    /// <summary>Reloads the open Animation-panel clip after its asset was saved from elsewhere (e.g. inspector event edits).</summary>
    public void NotifyClipReloadedFromDisk(string guid)
    {
        if (string.IsNullOrEmpty(guid) || AnimClipGuid != guid) return;
        AnimClip = AssetDatabase.LoadClip(guid);
        if (AnimRuntime != null && AnimClip != null) { AnimRuntime.Clip = AnimClip; SampleAnimation(); }
        _animBaselineJson = AnimClip != null ? ClipJson(AnimClip) : "";
    }

    void ReloadOpenController()
    {
        if (string.IsNullOrEmpty(ControllerGuid)) return;
        var entry = AssetDatabase.GetEntry(ControllerGuid);
        if (entry == null || entry.Kind != AssetKind.Controller) return;
        ControllerData = AssetDatabase.LoadController(ControllerGuid);
        _controllerBaselineJson = ControllerData != null ? ControllerJson(ControllerData) : "";
        if (ControllerData != null)
        {
            if (SelectedControllerLayer >= ControllerData.Layers.Count) SelectedControllerLayer = ControllerData.Layers.Count - 1;
            var states = ActiveControllerStates;
            if (SelectedControllerState >= states.Count) SelectedControllerState = states.Count - 1;
            if (SelectedControllerState < 0 && states.Count > 0) SelectedControllerState = 0;
        }
        SelectedControllerTransition = -1;
        Panels.SetAnimatorAnySelection(false);
        RebuildControllerPreview();
    }
}
