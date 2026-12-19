namespace Orion;

public sealed class Transform : Component
{
    Vector3 _localPosition;
    Quaternion _localRotation = Quaternion.identity;
    Vector3 _localScale = Vector3.one;
    Transform _parent;
    readonly List<Transform> _children = new();
    internal int Version;
    int _cachedParentVersion = -1;
    Matrix4x4 _cachedLocalToWorld;
    bool _hasCached;

    internal void InternalAttach(GameObject go) { GameObject = go; }

    public IReadOnlyList<Transform> Children => _children;
    public int ChildCount => _children.Count;
    public Transform Parent => _parent;
    public Transform Root { get { var t = this; while (t._parent != null) t = t._parent; return t; } }
    public bool HasChanged => !_hasCached || (_parent != null && (_parent.Version != _cachedParentVersion || _parent.HasChanged));

    void Dirty() { Version++; }

    public Vector3 LocalPosition { get => _localPosition; set { if (_localPosition == value) return; _localPosition = value; Dirty(); } }
    public Quaternion LocalRotation { get => _localRotation; set { _localRotation = value.normalized; Dirty(); } }
    public Vector3 LocalEulerAngles { get => _localRotation.eulerAngles; set => LocalRotation = Quaternion.Euler(value); }
    public Vector3 LocalScale { get => _localScale; set { if (_localScale == value) return; _localScale = value; Dirty(); } }

    public Vector3 Position
    {
        get => _parent != null ? _parent.LocalToWorldMatrix.MultiplyPoint3x4(_localPosition) : _localPosition;
        set => LocalPosition = _parent != null ? _parent.LocalToWorldMatrix.Inverse().MultiplyPoint3x4(value) : value;
    }
    public Quaternion Rotation
    {
        get => _parent != null ? _parent.Rotation * _localRotation : _localRotation;
        set => LocalRotation = _parent != null ? _parent.Rotation.Inverse() * value : value;
    }
    public Vector3 EulerAngles { get => Rotation.eulerAngles; set => Rotation = Quaternion.Euler(value); }
    public Vector3 LossyScale
    {
        get
        {
            Vector3 s = _localScale;
            var p = _parent;
            while (p != null) { s = Vector3.Scale(s, p._localScale); p = p._parent; }
            return s;
        }
    }

    public Vector3 Forward => Rotation * Vector3.forward;
    public Vector3 Right => Rotation * Vector3.right;
    public Vector3 Up => Rotation * Vector3.up;

    public Matrix4x4 LocalMatrix => Matrix4x4.TRS(_localPosition, _localRotation, _localScale);
    public Matrix4x4 LocalToWorldMatrix
    {
        get
        {
            if (_parent == null)
            {
                if (!_hasCached || _cachedParentVersion != Version) { _cachedLocalToWorld = LocalMatrix; _cachedParentVersion = Version; _hasCached = true; }
                return _cachedLocalToWorld;
            }
            Matrix4x4 local = LocalMatrix;
            Matrix4x4 pw = _parent.LocalToWorldMatrix;
            _cachedParentVersion = _parent.Version;
            _hasCached = true;
            return pw * local;
        }
    }
    public Matrix4x4 WorldToLocalMatrix => LocalToWorldMatrix.Inverse();

    public void SetParent(Transform parent, bool worldPositionStays = true)
    {
        if (parent == _parent) return;
        if (parent != null)
        {
            // prevent cycles
            for (var t = parent; t != null; t = t._parent) if (t == this) return;
        }
        bool hadParent = _parent != null;
        Vector3 wp = Vector3.zero; Quaternion wr = Quaternion.identity; Vector3 ws = Vector3.one;
        if (worldPositionStays) { wp = Position; wr = Rotation; ws = LossyScale; }
        _parent?._children.Remove(this);
        _parent = parent;
        _parent?._children.Add(this);
        Dirty();
        if (!worldPositionStays) return;
        if (parent != null)
        {
            Position = wp; Rotation = wr;
            // keep the world scale: compensate for the new parent's lossy scale
            Vector3 ps = parent.LossyScale;
            LocalScale = new Vector3(MathF.Abs(ps.x) > 1e-6f ? ws.x / ps.x : _localScale.x,
                                     MathF.Abs(ps.y) > 1e-6f ? ws.y / ps.y : _localScale.y,
                                     MathF.Abs(ps.z) > 1e-6f ? ws.z / ps.z : _localScale.z);
        }
        else if (hadParent)
        {
            // moving to the scene root: the old world transform becomes the new local transform
            LocalPosition = wp; LocalRotation = wr; LocalScale = ws;
        }
    }

    public Transform GetChild(int index) => _children[index];
    public int GetSiblingIndex() => _parent == null ? 0 : _parent._children.IndexOf(this);
    public void SetSiblingIndex(int index)
    {
        var list = _parent?._children;
        if (list == null) return;
        list.Remove(this); list.Insert(Mathf.Clamp(index, 0, list.Count), this);
    }

    public Transform Find(string path)
    {
        if (string.IsNullOrEmpty(path)) return this;
        var parts = path.Split('/');
        Transform cur = this;
        foreach (var part in parts)
        {
            if (string.IsNullOrEmpty(part)) continue;
            Transform next = null;
            foreach (var c in cur._children) if (c.Name == part) { next = c; break; }
            if (next == null) return null;
            cur = next;
        }
        return cur;
    }

    public Vector3 TransformPoint(Vector3 p) => LocalToWorldMatrix.MultiplyPoint3x4(p);
    public Vector3 InverseTransformPoint(Vector3 p) => WorldToLocalMatrix.MultiplyPoint3x4(p);
    public Vector3 TransformDirection(Vector3 d) => Rotation * d;
    public Vector3 InverseTransformDirection(Vector3 d) => Rotation.Inverse() * d;

    /// <summary>Returns full hierarchy path like "Root/Child/Leaf".</summary>
    public string GetPath()
    {
        var stack = new List<string>();
        for (var t = this; t != null; t = t._parent) stack.Add(t.Name);
        stack.Reverse();
        return string.Join("/", stack);
    }
}
