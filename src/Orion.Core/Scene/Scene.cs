using System.Collections;

namespace Orion;

/// <summary>Scene-level lighting / atmosphere settings saved inside the .scene file (HDRI environment, height fog, tone mapping).</summary>
public sealed class SceneLighting
{
    public string EnvironmentGuid = "";      // AssetDatabase GUID of an .hdr equirectangular environment (empty = procedural sky)
    public float EnvironmentIntensity = 1f;
    public float EnvironmentRotation = 0f;   // yaw in degrees
    public float HeightFogDensity = 0f;
    public float HeightFogBaseHeight = 0f;
    public float HeightFogFalloff = 0.45f;
    public int TonemapMode = 0;              // 0 ACES, 1 Khronos Neutral, 2 Reinhard
    // R4 post-processing / temporal options
    public bool Taa = false;
    public bool AutoExposure = false;
    public bool Ssr = false;
    public float SsrIntensity = 0.85f;
    public float SsrMaxDistance = 16f;
    public string LutGuid = "";
    public float LutIntensity = 1f;
    // R6: post-process / sky shader graphs
    public string PostGraphGuid = "";
    public string SkyGraphGuid = "";
    // optional editor Scene-view camera hint saved with the scene (target / yaw / pitch / distance)
    public bool HasViewHint = false;
    public Vector3 ViewTarget = new Vector3(0f, 1.35f, 1f);
    public float ViewYaw = -7f, ViewPitch = 12f, ViewDist = 11.2f;

    public bool IsDefault => string.IsNullOrEmpty(EnvironmentGuid) && EnvironmentIntensity == 1f && EnvironmentRotation == 0f
        && HeightFogDensity == 0f && HeightFogBaseHeight == 0f && HeightFogFalloff == 0.45f && TonemapMode == 0
        && !Taa && !AutoExposure && !Ssr && SsrIntensity == 0.85f && SsrMaxDistance == 16f && string.IsNullOrEmpty(LutGuid) && LutIntensity == 1f && string.IsNullOrEmpty(PostGraphGuid) && string.IsNullOrEmpty(SkyGraphGuid) && !HasViewHint;
    public SceneLighting Clone() => (SceneLighting)MemberwiseClone();
}

public sealed class Scene
{
    public string Name { get; set; } = "Untitled";
    public string FilePath { get; set; }
    public readonly List<GameObject> Roots = new();
    public event Action<Scene> Changed;
    public bool SuppressChanged;
    /// <summary>Lighting / atmosphere options that travel with the scene (serialized into the .scene file).</summary>
    public SceneLighting Lighting = new();

    public void MarkChanged() { if (!SuppressChanged) Changed?.Invoke(this); }

    public GameObject CreateGameObject(string name = "GameObject", Transform parent = null)
    {
        var go = new GameObject(name) { Scene = this };
        if (parent != null) { go.Transform.SetParent(parent, false); }
        else Roots.Add(go);
        MarkChanged();
        return go;
    }

    public void RegisterRoot(GameObject go) { if (!Roots.Contains(go)) Roots.Add(go); go.Scene = this; }
    /// <summary>Assigns this scene to a GameObject and its whole subtree (used after Clone / paste / reparent).</summary>
    public void AssignSceneRecursive(GameObject go)
    {
        if (go == null) return;
        go.Scene = this;
        foreach (var c in go.Transform.Children) AssignSceneRecursive(c.GameObject);
    }

    public void Destroy(GameObject go)
    {
        if (go == null) return;
        if (go.Transform.Parent != null) go.Transform.SetParent(null, false);
        Roots.Remove(go);
        foreach (var c in go.Components.ToArray()) { if (c.Enabled) c.OnDisable(); c.OnDestroy(); c.IsDestroyed = true; }
        foreach (var child in go.Transform.Children.ToArray()) Destroy(child.GameObject);
        go.IsDestroyed = true;
        MarkChanged();
    }

    public void Clear() { Roots.Clear(); MarkChanged(); }

    public IEnumerable<Transform> RootTransforms { get { foreach (var r in Roots) yield return r.Transform; } }

    public IEnumerable<GameObject> AllGameObjects()
    {
        var stack = new Stack<Transform>();
        for (int i = Roots.Count - 1; i >= 0; i--) stack.Push(Roots[i].Transform);
        while (stack.Count > 0)
        {
            var t = stack.Pop();
            yield return t.GameObject;
            for (int i = t.ChildCount - 1; i >= 0; i--) stack.Push(t.GetChild(i));
        }
    }

    public IEnumerable<T> FindComponents<T>() where T : Component
    {
        foreach (var go in AllGameObjects()) { var c = go.GetComponent<T>(); if (c != null) yield return c; }
    }

    public T FindComponentOfType<T>() where T : Component
    {
        foreach (var c in FindComponents<T>()) return c;
        return null;
    }

    public GameObject Find(string nameOrPath)
    {
        foreach (var go in AllGameObjects())
        {
            if (go.Name == nameOrPath || go.Transform.GetPath() == nameOrPath) return go;
        }
        return null;
    }

    public Camera MainCamera => FindComponents<Camera>().FirstOrDefault(c => c.Enabled && c.GameObject.ActiveInHierarchy);

    /// <summary>Drives Unity-style lifecycle callbacks (Start / Update / LateUpdate) for active behaviours.</summary>
    public void Update(float dt)
    {
        foreach (var go in AllGameObjects().ToArray())
        {
            if (go.IsDestroyed || !go.ActiveInHierarchy) continue;
            foreach (var c in go.Components.ToArray())
            {
                if (!c.Enabled) continue;
                if (!c.s_Started) { c.s_Started = true; c.Start(); }
                c.Update(dt);
            }
        }
        foreach (var go in AllGameObjects().ToArray())
        {
            if (go.IsDestroyed || !go.ActiveInHierarchy) continue;
            foreach (var c in go.Components.ToArray()) if (c.Enabled) c.LateUpdate(dt);
        }
    }

    public void InvokeAwakeAndEnable()
    {
        foreach (var go in AllGameObjects().ToArray())
        {
            if (!go.ActiveInHierarchy) continue;
            foreach (var c in go.Components.ToArray())
            {
                if (!c.Enabled) continue;
                c.Awake();
                c.OnEnable();
            }
        }
    }
}
