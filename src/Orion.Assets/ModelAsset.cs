using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orion.Assets;

/// <summary>One bone (glTF node) of an imported model's skeleton in bind pose. Index order is depth-first pre-order (parents before children).</summary>
public sealed class SkeletonBone
{
    public string Name = "";
    public int Parent = -1;
    public Vector3 LocalPosition = Vector3.zero;
    public Quaternion LocalRotation = Quaternion.identity;
    public Vector3 LocalScale = Vector3.one;
    /// <summary>Inverse bind matrix in model-root space (palette matrix = jointRelativeToRenderer * InverseBind).</summary>
    public Matrix4x4 InverseBind = Matrix4x4.identity;
    /// <summary>Skinning palette slot (0..PaletteCount-1) this bone drives, or -1 when the bone is not skinned.</summary>
    public int BindIndex = -1;
}

/// <summary>
/// Imported model asset (glTF 2.0): merged skinned mesh, skeleton hierarchy with inverse bind matrices, embedded materials and
/// the names of the skeletal animation clips extracted next to the model. Stored in Library/Artifacts/&lt;guid&gt;.model.
/// </summary>
public sealed class ModelAsset
{
    public string Name = "Model";
    public string SourcePath = "";
    public MeshData Mesh = new();
    public readonly List<SkeletonBone> Bones = new();
    public readonly List<MaterialData> Materials = new();
    /// <summary>Names of the skeletal animation clips extracted from the source file (also stored as .anim assets).</summary>
    public readonly List<string> ClipNames = new();
    public int PaletteCount;
    public int AnimationCount;
    public int SourceNodeCount;
    public int SourceMeshCount;
    public int SkippedChannels;

    public bool HasSkeleton => Bones.Count > 0;
    public int JointCount => PaletteCount;

    public string GetBonePath(int boneIndex)
    {
        if (boneIndex < 0 || boneIndex >= Bones.Count) return "";
        var parts = new List<string>();
        int cur = boneIndex;
        int guard = 0;
        while (cur >= 0 && cur < Bones.Count && guard++ < 512)
        {
            parts.Add(Bones[cur].Name);
            cur = Bones[cur].Parent;
        }
        parts.Reverse();
        return string.Join("/", parts);
    }

    public int FindBone(string path)
    {
        if (string.IsNullOrEmpty(path)) return -1;
        for (int i = 0; i < Bones.Count; i++)
            if (GetBonePath(i) == path) return i;
        // fall back to a unique suffix match (path relative to a sub-root)
        int found = -1;
        for (int i = 0; i < Bones.Count; i++)
        {
            string p = GetBonePath(i);
            if (p.EndsWith("/" + path, StringComparison.Ordinal)) { if (found >= 0) return -1; found = i; }
        }
        return found;
    }

    // ---------------------------------------------------------------- artifact serialization
    public JsonObject ToMetaJson()
    {
        var o = new JsonObject { ["name"] = Name, ["source"] = SourcePath, ["palette"] = PaletteCount, ["animations"] = AnimationCount, ["nodes"] = SourceNodeCount, ["meshes"] = SourceMeshCount, ["skippedChannels"] = SkippedChannels };
        var bones = new JsonArray();
        foreach (var b in Bones)
        {
            bones.Add(new JsonObject
            {
                ["name"] = b.Name, ["parent"] = b.Parent,
                ["p"] = new JsonArray(b.LocalPosition.x, b.LocalPosition.y, b.LocalPosition.z),
                ["r"] = new JsonArray(b.LocalRotation.x, b.LocalRotation.y, b.LocalRotation.z, b.LocalRotation.w),
                ["s"] = new JsonArray(b.LocalScale.x, b.LocalScale.y, b.LocalScale.z),
                ["ib"] = MatrixArray(b.InverseBind),
                ["bind"] = b.BindIndex,
            });
        }
        o["bones"] = bones;
        var mats = new JsonArray();
        foreach (var m in Materials) mats.Add(m.ToJson());
        o["materials"] = mats;
        var clips = new JsonArray();
        foreach (var c in ClipNames) clips.Add(c);
        o["clips"] = clips;
        return o;
    }

    public static ModelAsset FromMetaJson(JsonObject o)
    {
        var m = new ModelAsset();
        if (o == null) return m;
        m.Name = (string)o["name"] ?? m.Name;
        m.SourcePath = (string)o["source"] ?? "";
        m.PaletteCount = o["palette"] != null ? (int)o["palette"] : 0;
        m.AnimationCount = o["animations"] != null ? (int)o["animations"] : 0;
        m.SourceNodeCount = o["nodes"] != null ? (int)o["nodes"] : 0;
        m.SourceMeshCount = o["meshes"] != null ? (int)o["meshes"] : 0;
        m.SkippedChannels = o["skippedChannels"] != null ? (int)o["skippedChannels"] : 0;
        if (o["bones"] is JsonArray ba)
        {
            foreach (var bn in ba)
            {
                if (bn is not JsonObject bo) continue;
                var b = new SkeletonBone { Name = (string)bo["name"] ?? "", Parent = bo["parent"] != null ? (int)bo["parent"] : -1, BindIndex = bo["bind"] != null ? (int)bo["bind"] : -1 };
                if (bo["p"] is JsonArray p && p.Count >= 3) b.LocalPosition = new Vector3((float)p[0], (float)p[1], (float)p[2]);
                if (bo["r"] is JsonArray r && r.Count >= 4) b.LocalRotation = new Quaternion((float)r[0], (float)r[1], (float)r[2], (float)r[3]);
                if (bo["s"] is JsonArray s && s.Count >= 3) b.LocalScale = new Vector3((float)s[0], (float)s[1], (float)s[2]);
                if (bo["ib"] is JsonArray ib && ib.Count >= 16) b.InverseBind = ReadMatrix(ib);
                m.Bones.Add(b);
            }
        }
        if (o["materials"] is JsonArray ma)
            foreach (var mn in ma) if (mn is JsonObject mo) m.Materials.Add(MaterialData.FromJson(mo));
        if (o["clips"] is JsonArray ca)
            foreach (var cn in ca) if (cn is JsonValue cv && cv.TryGetValue<string>(out var cs)) m.ClipNames.Add(cs ?? "");
        return m;
    }

    static JsonArray MatrixArray(Matrix4x4 m) => new JsonArray(
        m.m0, m.m1, m.m2, m.m3, m.m4, m.m5, m.m6, m.m7, m.m8, m.m9, m.m10, m.m11, m.m12, m.m13, m.m14, m.m15);

    static Matrix4x4 ReadMatrix(JsonArray a)
    {
        Matrix4x4 m = default;
        float[] v = new float[16];
        for (int i = 0; i < 16; i++) v[i] = (float)a[i];
        m.m0 = v[0]; m.m1 = v[1]; m.m2 = v[2]; m.m3 = v[3];
        m.m4 = v[4]; m.m5 = v[5]; m.m6 = v[6]; m.m7 = v[7];
        m.m8 = v[8]; m.m9 = v[9]; m.m10 = v[10]; m.m11 = v[11];
        m.m12 = v[12]; m.m13 = v[13]; m.m14 = v[14]; m.m15 = v[15];
        return m;
    }
}
