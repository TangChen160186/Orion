using Orion.Assets;

namespace Orion.Editor;

/// <summary>Instantiates imported glTF models into a scene: root object with a SkinnedMeshRenderer, a "Skeleton" child holding
/// the bind-pose bone hierarchy and an Animator bound to one of the extracted skeletal clips.</summary>
public static class ModelInstance
{
    public const string SkeletonChildName = "Skeleton";

    public static string PreferredClipGuid(string modelGuid, string preferredName = "Idle")
    {
        var clips = AssetDatabase.GetGeneratedClips(modelGuid);
        if (clips.Count == 0) return "";
        var pref = clips.FirstOrDefault(c => string.Equals(c.Name, preferredName, StringComparison.OrdinalIgnoreCase)) ?? clips[0];
        return pref.Guid;
    }

    public static float DefaultUniformScale(ModelAsset model, float targetHeight = 1.85f)
    {
        if (model?.Mesh == null) return 1f;
        float h = model.Mesh.Bounds.size.y;
        if (h < 0.01f) return 1f;
        return Mathf.Clamp(targetHeight / h, 0.01f, 100f);
    }

    public static GameObject Instantiate(Scene scene, string modelGuid, string clipGuid = null, Vector3? position = null, Quaternion? rotation = null, float uniformScale = 1f, string name = null, Transform parent = null)
    {
        if (scene == null) return null;
        var model = AssetDatabase.LoadModel(modelGuid);
        if (model == null || model.Mesh == null) return null;
        var root = scene.CreateGameObject(name ?? model.Name, parent);
        root.Transform.LocalPosition = position ?? Vector3.zero;
        root.Transform.LocalRotation = rotation ?? Quaternion.identity;
        root.Transform.LocalScale = new Vector3(uniformScale, uniformScale, uniformScale);
        root.AddComponent(new SkinnedMeshRenderer { ModelGuid = modelGuid });

        var skel = scene.CreateGameObject(SkeletonChildName, root.Transform);
        skel.Transform.LocalPosition = Vector3.zero;
        skel.Transform.LocalRotation = Quaternion.identity;
        skel.Transform.LocalScale = Vector3.one;

        var boneTransforms = new Transform[model.Bones.Count];
        for (int i = 0; i < model.Bones.Count; i++)
        {
            var b = model.Bones[i];
            Transform p = b.Parent >= 0 && b.Parent < i ? boneTransforms[b.Parent] : skel.Transform;
            var go = scene.CreateGameObject(b.Name, p);
            go.Transform.LocalPosition = b.LocalPosition;
            go.Transform.LocalRotation = b.LocalRotation;
            go.Transform.LocalScale = b.LocalScale;
            boneTransforms[i] = go.Transform;
        }
        if (!string.IsNullOrEmpty(clipGuid))
            root.AddComponent(new Animator { ClipGuid = clipGuid, Loop = true, PlayOnAwake = true, Speed = 1f });
        scene.AssignSceneRecursive(root);
        return root;
    }

    /// <summary>Restores every bone to the bind pose stored in the model asset (called before previewing another imported clip).</summary>
    public static bool ResetSkeleton(GameObject root, ModelAsset model)
    {
        if (root == null || model == null) return false;
        var skel = root.Transform.Find(SkeletonChildName);
        if (skel == null) return false;
        var scratch = new List<Transform>();
        CollectBones(skel, scratch);
        if (scratch.Count != model.Bones.Count) return false;
        for (int i = 0; i < model.Bones.Count; i++)
        {
            var b = model.Bones[i];
            scratch[i].LocalPosition = b.LocalPosition;
            scratch[i].LocalRotation = b.LocalRotation;
            scratch[i].LocalScale = b.LocalScale;
        }
        return true;
    }

    static void CollectBones(Transform t, List<Transform> list)
    {
        for (int i = 0; i < t.ChildCount; i++)
        {
            var c = t.GetChild(i);
            list.Add(c);
            CollectBones(c, list);
        }
    }

    public static bool IsModelRoot(GameObject go) => go != null && go.GetComponent<SkinnedMeshRenderer>() != null;
}
