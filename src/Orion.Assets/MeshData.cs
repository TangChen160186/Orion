using System.Runtime.InteropServices;

namespace Orion.Assets;

[StructLayout(LayoutKind.Sequential)]
public struct Vertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector4 Tangent;
    public Vector2 UV;
    /// <summary>GPU skinning: 4 joint palette indices stored as floats (ignored for static meshes).</summary>
    public Vector4 Joints;
    /// <summary>GPU skinning: 4 normalized weights matching <see cref="Joints"/>.</summary>
    public Vector4 Weights;
    public Vertex(Vector3 p, Vector3 n, Vector4 t, Vector2 uv)
    {
        Position = p; Normal = n; Tangent = t; UV = uv;
        Joints = Vector4.zero; Weights = new Vector4(1f, 0f, 0f, 0f);
    }
    public Vertex(Vector3 p, Vector3 n, Vector4 t, Vector2 uv, Vector4 joints, Vector4 weights)
    {
        Position = p; Normal = n; Tangent = t; UV = uv; Joints = joints; Weights = weights;
    }
    /// <summary>50 bytes of position/normal/tangent/UV + 32 bytes of skinning data (joints + weights).</summary>
    public const int SizeInBytes = 80;
}

public sealed class SubMesh
{
    public int IndexStart;
    public int IndexCount;
    public string Name = "";
    /// <summary>Material slot of this sub-mesh (index into the model's embedded materials; 0 for plain OBJ meshes).</summary>
    public int MaterialIndex;
}

/// <summary>Morph target (blend shape) of a mesh: per-vertex position / normal deltas in mesh (model root) space.</summary>
public sealed class MorphTarget
{
    public string Name = "Morph";
    public Vector3[] PositionDeltas = Array.Empty<Vector3>();
    public Vector3[] NormalDeltas = Array.Empty<Vector3>();
}

/// <summary>CPU-side mesh data shared by importers, primitives, physics and the GPU renderer.</summary>
public sealed class MeshData
{
    public string Name = "Mesh";
    public Vertex[] Vertices = Array.Empty<Vertex>();
    public uint[] Indices = Array.Empty<uint>();
    public Bounds Bounds = new(Vector3.zero, Vector3.zero);
    public List<SubMesh> SubMeshes = new();
    /// <summary>Optional morph targets (blend shapes); each target's deltas align with <see cref="Vertices"/>.</summary>
    public List<MorphTarget> MorphTargets = new();

    public int VertexCount => Vertices.Length;
    public int TriangleCount => Indices.Length / 3;
    public bool HasSubMeshes => SubMeshes.Count > 0;
    public bool HasMorphTargets => MorphTargets.Count > 0;

    public void RecalculateBounds()
    {
        if (Vertices.Length == 0) { Bounds = new Bounds(Vector3.zero, Vector3.zero); return; }
        Vector3 mn = Vertices[0].Position, mx = mn;
        for (int i = 1; i < Vertices.Length; i++) { mn = Vector3.Min(mn, Vertices[i].Position); mx = Vector3.Max(mx, Vertices[i].Position); }
        Bounds = new Bounds((mn + mx) * 0.5f, mx - mn);
    }

    public void RecalculateNormals()
    {
        var normals = new Vector3[Vertices.Length];
        for (int i = 0; i < Indices.Length; i += 3)
        {
            int a = (int)Indices[i], b = (int)Indices[i + 1], c = (int)Indices[i + 2];
            Vector3 n = Vector3.Cross(Vertices[b].Position - Vertices[a].Position, Vertices[c].Position - Vertices[a].Position);
            normals[a] += n; normals[b] += n; normals[c] += n;
        }
        for (int i = 0; i < Vertices.Length; i++) Vertices[i].Normal = normals[i].normalized;
    }

    public void RecalculateTangents()
    {
        var tan = new Vector3[Vertices.Length]; var bitan = new Vector3[Vertices.Length];
        for (int i = 0; i < Indices.Length; i += 3)
        {
            int a = (int)Indices[i], b = (int)Indices[i + 1], c = (int)Indices[i + 2];
            Vector3 p0 = Vertices[a].Position, p1 = Vertices[b].Position, p2 = Vertices[c].Position;
            Vector2 w0 = Vertices[a].UV, w1 = Vertices[b].UV, w2 = Vertices[c].UV;
            Vector3 e1 = p1 - p0, e2 = p2 - p0;
            Vector2 d1 = w1 - w0, d2 = w2 - w0;
            float det = d1.x * d2.y - d2.x * d1.y;
            if (MathF.Abs(det) < 1e-8f) continue;
            float r = 1f / det;
            Vector3 t = (e1 * d2.y - e2 * d1.y) * r;
            Vector3 bt = (e2 * d1.x - e1 * d2.x) * r;
            tan[a] += t; tan[b] += t; tan[c] += t;
            bitan[a] += bt; bitan[b] += bt; bitan[c] += bt;
        }
        for (int i = 0; i < Vertices.Length; i++)
        {
            Vector3 n = Vertices[i].Normal.normalized;
            Vector3 t = tan[i] - n * Vector3.Dot(n, tan[i]);
            if (t.sqrMagnitude < 1e-8f) { t = Vector3.Cross(n, MathF.Abs(n.y) < 0.99f ? Vector3.up : Vector3.right); }
            t.Normalize();
            float w = Vector3.Dot(Vector3.Cross(n, t), bitan[i]) < 0f ? -1f : 1f;
            Vertices[i].Normal = n;
            Vertices[i].Tangent = new Vector4(t.x, t.y, t.z, w);
        }
    }

    public MeshData Clone()
    {
        var m = new MeshData { Name = Name, Vertices = (Vertex[])Vertices.Clone(), Indices = (uint[])Indices.Clone(), Bounds = Bounds };
        foreach (var s in SubMeshes) m.SubMeshes.Add(new SubMesh { IndexStart = s.IndexStart, IndexCount = s.IndexCount, Name = s.Name, MaterialIndex = s.MaterialIndex });
        foreach (var t in MorphTargets)
            m.MorphTargets.Add(new MorphTarget { Name = t.Name, PositionDeltas = (Vector3[])t.PositionDeltas.Clone(), NormalDeltas = (Vector3[])t.NormalDeltas.Clone() });
        return m;
    }

    public void AddSubMesh(int indexStart, int indexCount, string name = "", int materialIndex = 0)
        => SubMeshes.Add(new SubMesh { IndexStart = indexStart, IndexCount = indexCount, Name = name, MaterialIndex = materialIndex });

    // ---------------------------------------------------------------- primitives
    public static MeshData CreatePlane(float size = 1f, float tiling = 1f)
    {
        float h = size * 0.5f;
        var m = new MeshData { Name = "Plane" };
        m.Vertices = new[]
        {
            new Vertex(new Vector3(-h, 0, -h), Vector3.up, new Vector4(1, 0, 0, -1), new Vector2(0, 0)),
            new Vertex(new Vector3(-h, 0,  h), Vector3.up, new Vector4(1, 0, 0, -1), new Vector2(0, tiling)),
            new Vertex(new Vector3( h, 0,  h), Vector3.up, new Vector4(1, 0, 0, -1), new Vector2(tiling, tiling)),
            new Vertex(new Vector3( h, 0, -h), Vector3.up, new Vector4(1, 0, 0, -1), new Vector2(tiling, 0)),
        };
        m.Indices = new uint[] { 0, 1, 2, 0, 2, 3 };
        m.RecalculateBounds();
        return m;
    }

    public static MeshData CreateCube(float size = 1f)
    {
        float h = size * 0.5f;
        var m = new MeshData { Name = "Cube" };
        var v = new List<Vertex>(); var idx = new List<uint>();
        void Face(Vector3 n, Vector3 right, Vector3 up)
        {
            uint b = (uint)v.Count;
            Vector3 c = n * h;
            Vector3 tangent = right;
            v.Add(new Vertex(c - right * h - up * h, n, new Vector4(tangent.x, tangent.y, tangent.z, -1), new Vector2(0, 0)));
            v.Add(new Vertex(c - right * h + up * h, n, new Vector4(tangent.x, tangent.y, tangent.z, -1), new Vector2(0, 1)));
            v.Add(new Vertex(c + right * h + up * h, n, new Vector4(tangent.x, tangent.y, tangent.z, -1), new Vector2(1, 1)));
            v.Add(new Vertex(c + right * h - up * h, n, new Vector4(tangent.x, tangent.y, tangent.z, -1), new Vector2(1, 0)));
            idx.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
        }
        Face(Vector3.forward, Vector3.right, Vector3.up);
        Face(Vector3.back, Vector3.left, Vector3.up);
        Face(Vector3.right, Vector3.back, Vector3.up);
        Face(Vector3.left, Vector3.forward, Vector3.up);
        Face(Vector3.up, Vector3.right, Vector3.back);
        Face(Vector3.down, Vector3.right, Vector3.forward);
        m.Vertices = v.ToArray(); m.Indices = idx.ToArray(); m.RecalculateBounds();
        return m;
    }

    public static MeshData CreateSphere(float radius = 0.5f, int longitude = 48, int latitude = 24)
    {
        var m = new MeshData { Name = "Sphere" };
        var v = new List<Vertex>(); var idx = new List<uint>();
        for (int y = 0; y <= latitude; y++)
        {
            float fy = (float)y / latitude, theta = fy * MathF.PI;
            float sy = MathF.Cos(theta), r = MathF.Sin(theta);
            for (int x = 0; x <= longitude; x++)
            {
                float fx = (float)x / longitude, phi = fx * MathF.PI * 2f;
                Vector3 n = new(r * MathF.Cos(phi), sy, r * MathF.Sin(phi));
                Vector3 t = new(-MathF.Sin(phi), 0, MathF.Cos(phi));
                v.Add(new Vertex(n * radius, n, new Vector4(t.x, t.y, t.z, 1f), new Vector2(fx, 1f - fy)));
            }
        }
        int stride = longitude + 1;
        for (int y = 0; y < latitude; y++)
            for (int x = 0; x < longitude; x++)
            {
                uint a = (uint)(y * stride + x), b = (uint)((y + 1) * stride + x);
                idx.AddRange(new[] { a, a + 1, (uint)(b + 1), a, (uint)(b + 1), b });
            }
        m.Vertices = v.ToArray(); m.Indices = idx.ToArray(); m.RecalculateBounds();
        return m;
    }

    public static MeshData CreateTorus(float majorRadius = 0.5f, float minorRadius = 0.2f, int majorSeg = 48, int minorSeg = 24)
    {
        var m = new MeshData { Name = "Torus" };
        var v = new List<Vertex>(); var idx = new List<uint>();
        for (int i = 0; i <= majorSeg; i++)
        {
            float u = (float)i / majorSeg, phi = u * MathF.PI * 2f;
            Vector3 center = new(MathF.Cos(phi) * majorRadius, 0, MathF.Sin(phi) * majorRadius);
            Vector3 outward = new(MathF.Cos(phi), 0, MathF.Sin(phi));
            for (int j = 0; j <= minorSeg; j++)
            {
                float w = (float)j / minorSeg, theta = w * MathF.PI * 2f;
                Vector3 n = outward * MathF.Cos(theta) + Vector3.up * MathF.Sin(theta);
                Vector3 pos = center + n * minorRadius;
                Vector3 tangent = new(-MathF.Sin(phi), 0, MathF.Cos(phi));
                v.Add(new Vertex(pos, n, new Vector4(tangent.x, tangent.y, tangent.z, 1f), new Vector2(u * 3f, w)));
            }
        }
        int stride = minorSeg + 1;
        for (int i = 0; i < majorSeg; i++)
            for (int j = 0; j < minorSeg; j++)
            {
                uint a = (uint)(i * stride + j), b = (uint)((i + 1) * stride + j);
                idx.AddRange(new[] { a, (uint)(a + 1), b });
                idx.AddRange(new[] { a + 1, (uint)(b + 1), b });
            }
        m.Vertices = v.ToArray(); m.Indices = idx.ToArray(); m.RecalculateBounds();
        return m;
    }

    public static MeshData CreateCylinder(float radius = 0.5f, float height = 1f, int segments = 40)
    {
        var m = new MeshData { Name = "Cylinder" };
        var v = new List<Vertex>(); var idx = new List<uint>();
        float h = height * 0.5f;
        // side
        for (int i = 0; i <= segments; i++)
        {
            float u = (float)i / segments, phi = u * MathF.PI * 2f;
            Vector3 n = new(MathF.Cos(phi), 0, MathF.Sin(phi));
            v.Add(new Vertex(n * radius + Vector3.up * h, n, new Vector4(-MathF.Sin(phi), 0, MathF.Cos(phi), 1), new Vector2(u, 1)));
            v.Add(new Vertex(n * radius - Vector3.up * h, n, new Vector4(-MathF.Sin(phi), 0, MathF.Cos(phi), 1), new Vector2(u, 0)));
        }
        for (int i = 0; i < segments; i++)
        {
            uint a = (uint)(i * 2), b = a + 1, c = a + 2, d = a + 3;
            idx.AddRange(new[] { a, c, b, c, d, b });
        }
        // caps
        for (int cap = 0; cap < 2; cap++)
        {
            float y = cap == 0 ? h : -h; Vector3 n = cap == 0 ? Vector3.up : Vector3.down;
            uint center = (uint)v.Count;
            v.Add(new Vertex(new Vector3(0, y, 0), n, new Vector4(1, 0, 0, 1), new Vector2(0.5f, 0.5f)));
            for (int i = 0; i <= segments; i++)
            {
                float phi = (float)i / segments * MathF.PI * 2f;
                Vector3 p = new(MathF.Cos(phi) * radius, y, MathF.Sin(phi) * radius);
                v.Add(new Vertex(p, n, new Vector4(1, 0, 0, 1), new Vector2(0.5f + MathF.Cos(phi) * 0.5f, 0.5f + MathF.Sin(phi) * 0.5f)));
            }
            for (int i = 0; i < segments; i++)
            {
                uint a = center + 1 + (uint)i, b = a + 1;
                if (cap == 0) idx.AddRange(new[] { center, b, a }); else idx.AddRange(new[] { center, a, b });
            }
        }
        m.Vertices = v.ToArray(); m.Indices = idx.ToArray(); m.RecalculateBounds();
        return m;
    }

    /// <summary>Writes the mesh as a Wavefront OBJ (used to seed the sample project with real importable model files).</summary>
    public string ToObj()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# Orion Engine exported mesh");
        sb.AppendLine("o " + Name);
        foreach (var vtx in Vertices)
            sb.AppendLine(FormattableString.Invariant($"v {vtx.Position.x:F5} {vtx.Position.y:F5} {vtx.Position.z:F5}"));
        foreach (var vtx in Vertices)
            sb.AppendLine(FormattableString.Invariant($"vt {vtx.UV.x:F5} {vtx.UV.y:F5}"));
        foreach (var vtx in Vertices)
            sb.AppendLine(FormattableString.Invariant($"vn {vtx.Normal.x:F5} {vtx.Normal.y:F5} {vtx.Normal.z:F5}"));
        for (int i = 0; i < Indices.Length; i += 3)
        {
            uint a = Indices[i] + 1, b = Indices[i + 1] + 1, c = Indices[i + 2] + 1;
            sb.AppendLine($"f {a}/{a}/{a} {b}/{b}/{b} {c}/{c}/{c}");
        }
        return sb.ToString();
    }
}
