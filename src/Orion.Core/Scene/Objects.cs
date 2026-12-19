using System.Collections;

namespace Orion;

/// <summary>Base class for all engine objects (UnityEngine.Object equivalent).</summary>
public abstract class OrionObject
{
    static int s_NextId = 1000;
    public int InstanceId { get; internal set; } = Interlocked.Increment(ref s_NextId);
    public string Name { get; set; } = "";
    public bool IsDestroyed { get; internal set; }
    public static implicit operator bool(OrionObject o) => o is not null && !o.IsDestroyed;
    public override string ToString() => Name;
}

public abstract class Component : OrionObject
{
    public GameObject GameObject { get; internal set; }
    public Transform Transform => GameObject?.Transform;
    public bool Enabled { get; set; } = true;
    public bool EnabledInHierarchy => Enabled && GameObject != null && GameObject.ActiveInHierarchy;
    internal bool s_Started;

    protected internal virtual void Awake() { }
    protected internal virtual void OnEnable() { }
    protected internal virtual void Start() { }
    protected internal virtual void Update(float deltaTime) { }
    protected internal virtual void LateUpdate(float deltaTime) { }
    protected internal virtual void OnDisable() { }
    protected internal virtual void OnDestroy() { }
    protected internal virtual void OnValidate() { }
    protected internal virtual void Reset() { }

    public T GetComponent<T>() where T : Component => GameObject.GetComponent<T>();
    public T AddComponent<T>() where T : Component, new() => GameObject.AddComponent<T>();
}

public sealed class GameObject : OrionObject, IEnumerable<Component>
{
    public Scene Scene { get; internal set; }
    public Transform Transform { get; private set; }
    public readonly List<Component> Components = new();

    bool _activeSelf = true;
    public bool ActiveSelf { get => _activeSelf; set { if (_activeSelf == value) return; _activeSelf = value; Scene?.MarkChanged(); } }
    public bool ActiveInHierarchy => _activeSelf && (Transform.Parent == null || Transform.Parent.GameObject.ActiveInHierarchy);
    public string Tag { get; set; } = "Untagged";
    public int Layer { get; set; } = 0;

    public GameObject(string name = "GameObject")
    {
        Name = name;
        Transform = new Transform { GameObject = this, Name = name };
        Transform.InternalAttach(this);
        Components.Add(Transform);
    }

    public Component AddComponent(Component c) => AddComponentInternal(c);
    public T AddComponent<T>() where T : Component, new()
    {
        var c = new T();
        return (T)AddComponentInternal(c);
    }

    public Component AddComponentRaw(Component c)
    {
        c.GameObject = this;
        if (string.IsNullOrEmpty(c.Name)) c.Name = Name;
        Components.Add(c);
        return c;
    }

    public Component AddComponentInternal(Component c)
    {
        c.GameObject = this;
        if (string.IsNullOrEmpty(c.Name)) c.Name = Name;
        Components.Add(c);
        c.Awake();
        if (c.Enabled) c.OnEnable();
        c.Reset();
        Scene?.MarkChanged();
        return c;
    }

    public T GetComponent<T>() where T : Component
    {
        for (int i = 0; i < Components.Count; i++) if (Components[i] is T t) return t;
        return null;
    }

    public bool TryGetComponent<T>(out T component) where T : Component
    {
        component = GetComponent<T>();
        return component != null;
    }

    public int GetComponents<T>(List<T> results) where T : Component
    {
        results.Clear();
        for (int i = 0; i < Components.Count; i++) if (Components[i] is T t) results.Add(t);
        return results.Count;
    }

    public void RemoveComponent(Component c)
    {
        if (c == null || c is Transform || !Components.Contains(c)) return;
        if (c.Enabled) c.OnDisable();
        c.OnDestroy();
        c.IsDestroyed = true;
        Components.Remove(c);
        Scene?.MarkChanged();
    }

    public GameObject SetActive(bool value) { ActiveSelf = value; return this; }
    public GameObject SetName(string name) { Name = name; Transform.Name = name; foreach (var c in Components) c.Name = name; return this; }

    public GameObject Clone(Transform newParent = null)
    {
        var go = new GameObject(Name);
        go.ActiveSelf = ActiveSelf; go.Tag = Tag; go.Layer = Layer;
        go.Transform.LocalPosition = Transform.LocalPosition; go.Transform.LocalRotation = Transform.LocalRotation; go.Transform.LocalScale = Transform.LocalScale;
        foreach (var c in Components)
        {
            if (c is Transform) continue;
            var clone = (Component)Activator.CreateInstance(c.GetType());
            ComponentSerializer.CopyFields(c, clone);
            clone.Enabled = c.Enabled;
            go.AddComponentInternal(clone);
        }
        foreach (var child in Transform.Children.ToArray()) child.GameObject.Clone(go.Transform);
        if (newParent != null) go.Transform.SetParent(newParent, false);
        return go;
    }

    public IEnumerator<Component> GetEnumerator() => Components.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public override string ToString() => $"{Name} ({InstanceId})";
}
