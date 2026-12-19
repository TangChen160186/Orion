using System.Globalization;
using System.Text.Json;
using Orion.Assets;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    public IntPtr Hwnd => _hwnd;
    public string SplitterDrag;
    public Vector2 SplitterStartMouse;
    public float SplitterStartValue;

    public void Quit() => _window?.Close();

    static List<GameObject> TopMostSelected(List<GameObject> list)
    {
        var res = new List<GameObject>();
        foreach (var g in list)
        {
            if (g == null || g.IsDestroyed) continue;
            bool nested = false;
            for (var t = g.Transform.Parent; t != null; t = t.Parent) if (list.Contains(t.GameObject)) { nested = true; break; }
            if (!nested) res.Add(g);
        }
        return res;
    }

    public void DuplicateSelected()
    {
        if (SelectedObject == null) return;
        var tops = TopMostSelected(Selection.Count > 0 ? Selection : new List<GameObject> { SelectedObject });
        if (tops.Count == 0) return;
        SetUndoLabel(tops.Count > 1 ? $"Duplicate {tops.Count} objects" : "Duplicate " + tops[0].Name);
        var clones = new List<GameObject>();
        foreach (var go in tops)
        {
            var parent = go.Transform.Parent;
            var clone = go.Clone(parent);
            clone.SetName(go.Name + " (1)");
            if (parent == null) Scene.RegisterRoot(clone);
            Scene.AssignSceneRecursive(clone);
            clones.Add(clone);
        }
        Scene.MarkChanged();
        SelectMany(clones, clones[clones.Count - 1]);
    }

    public void DeleteSelected()
    {
        if (SelectedObject == null) return;
        var tops = TopMostSelected(Selection.Count > 0 ? Selection : new List<GameObject> { SelectedObject });
        if (tops.Count == 0) return;
        SetUndoLabel(tops.Count > 1 ? $"Delete {tops.Count} objects" : "Delete " + tops[0].Name);
        Deselect();
        foreach (var go in tops) Scene.Destroy(go);
    }

    public void CreateNewMaterial()
    {
        string rel = UniqueAssetPath(appFolder: "Assets/Materials", "New Material", ".mat");
        var data = new MaterialData { Name = Path.GetFileNameWithoutExtension(rel), AlbedoColor = new Color(0.75f, 0.75f, 0.78f), Smoothness = 0.5f };
        var entry = AssetDatabase.CreateMaterial(rel, data);
        ProjectFolder = "Assets/Materials";
        SelectAsset(AssetDatabase.GetEntry(entry.Guid));
    }

    public void CreateNewAnimation()
    {
        string rel = UniqueAssetPath("Assets/Animations", "New Animation", ".anim");
        var clip = new AnimationClipData { Name = Path.GetFileNameWithoutExtension(rel), Loop = true };
        var b = clip.GetOrAddBinding("", AnimatedProperty.LocalEulerY);
        b.Curve.Keys.Add(new Keyframe(0, 0, 90, 90, KeyInterpolation.Linear));
        b.Curve.Keys.Add(new Keyframe(2, 360, 90, 90, KeyInterpolation.Linear));
        var entry = AssetDatabase.CreateAnimation(rel, clip);
        ProjectFolder = "Assets/Animations";
        SelectAsset(AssetDatabase.GetEntry(entry.Guid));
        SetAnimClip(entry.Guid, SelectedObject);
    }

    public void CreateFolder(string rel)
    {
        string baseRel = rel; int n = 0; string candidate = rel;
        while (AssetDatabase.GetEntryByPath(candidate) != null) candidate = baseRel + " " + (++n);
        AssetDatabase.CreateFolder(candidate);
        ProjectFolder = candidate;
    }

    public void CreateLight(LightType type)
    {
        string name = type == LightType.Directional ? "Directional Light" : type == LightType.Point ? "Point Light" : "Spot Light";
        SetUndoLabel("Create " + name);
        var go = Scene.CreateGameObject(name);
        go.Transform.LocalPosition = _camTarget + new Vector3(0.6f, 2.4f, -1.2f);
        if (type == LightType.Directional) go.Transform.LocalRotation = Quaternion.Euler(48, -34, 0);
        else if (type == LightType.Spot) go.Transform.LocalRotation = Quaternion.Euler(58, -10, 0);
        var l = go.AddComponent(new Light { Type = type, Color = type == LightType.Directional ? new Color(1f, 0.95f, 0.86f) : new Color(1f, 0.85f, 0.65f), Intensity = type == LightType.Directional ? 3.0f : type == LightType.Point ? 9f : 40f, Range = 10f, CastShadows = type == LightType.Directional });
        Select(go);
    }

    public void CreateCamera()
    {
        SetUndoLabel("Create Camera");
        var go = Scene.CreateGameObject("Camera");
        go.Transform.LocalPosition = _camTarget + new Vector3(0, 0.8f, -3.5f);
        go.Transform.LocalRotation = Quaternion.LookRotation((_camTarget - go.Transform.LocalPosition).normalized);
        go.AddComponent(new Camera());
        Select(go);
    }

    public void AddComponentToSelected<T>() where T : Component, new()
    {
        if (SelectedObject == null) return;
        SetUndoLabel("Add " + typeof(T).Name);
        SelectedObject.AddComponent<T>();
    }

    public void AddComponentByTypeName(string typeName)
    {
        if (SelectedObject == null) return;
        SetUndoLabel("Add " + typeName);
        switch (typeName)
        {
            case "Mesh Renderer": SelectedObject.AddComponent<MeshRenderer>(); break;
            case "Mesh Filter": SelectedObject.AddComponent<MeshFilter>(); break;
            case "Skinned Mesh Renderer": SelectedObject.AddComponent<SkinnedMeshRenderer>(); break;
            case "Light": SelectedObject.AddComponent<Light>(); break;
            case "Camera": SelectedObject.AddComponent<Camera>(); break;
            case "Animator": SelectedObject.AddComponent<Animator>(); break;
            case "Two Bone IK": SelectedObject.AddComponent<TwoBoneIKConstraint>(); break;
            case "Look At IK": SelectedObject.AddComponent<LookAtIKConstraint>(); break;
            case "Multi Bone IK": SelectedObject.AddComponent<MultiBoneIKConstraint>(); break;
            case "Foot Grounder": SelectedObject.AddComponent<FootGrounderConstraint>(); break;
            case "LOD Group": SelectedObject.AddComponent<LODGroup>(); break;
            case "Decal": SelectedObject.AddComponent<DecalRenderer>(); break;
            case "Particle System": SelectedObject.AddComponent<ParticleSystem>(); break;
            case "Spring Bones": SelectedObject.AddComponent<SpringBoneConstraint>(); break;
            case "Ragdoll": SelectedObject.AddComponent<RagdollConstraint>(); break;
            case "Rigidbody": SelectedObject.AddComponent<Rigidbody>(); break;
            case "Box Collider": SelectedObject.AddComponent<BoxCollider>(); break;
            case "Sphere Collider": SelectedObject.AddComponent<SphereCollider>(); break;
            case "Capsule Collider": SelectedObject.AddComponent<CapsuleCollider>(); break;
            case "Mesh Collider": SelectedObject.AddComponent<MeshCollider>(); break;
        }
    }

    static string UniqueAssetPath(string appFolder, string baseName, string ext)
    {
        string rel = $"{appFolder}/{baseName}{ext}"; int n = 1;
        while (File.Exists(AssetDatabase.FullFromRel(rel))) rel = $"{appFolder}/{baseName} {n++}{ext}";
        return rel;
    }

    public void SaveMaterialLive(string guid, MaterialData data)
    {
        string after = MaterialJson(data);
        if (!_matBaseline.TryGetValue(guid, out var before)) before = after;
        AssetDatabase.SaveMaterial(guid, data);
        if (before != after)
        {
            PushAssetUndo(UndoKind.Material, guid, before, after, "Edit Material");
            _matBaseline[guid] = after;
        }
    }

    public void SelectAssetByGuid(string guid)
    {
        var e = AssetDatabase.GetEntry(guid);
        if (e != null) SelectAsset(e);
    }

    // ---- shape/enum helpers used by inspector
    public static string[] LightTypeNames = { "Directional", "Point", "Spot" };
}
