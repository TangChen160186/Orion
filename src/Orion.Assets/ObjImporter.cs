using System.Globalization;

namespace Orion.Assets;

/// <summary>Wavefront OBJ importer: triangulates n-gons, splits sub-meshes per object/group, generates normals/tangents.</summary>
public static class ObjImporter
{
    public sealed class Result
    {
        public MeshData Mesh;
        public List<string> MaterialLibraries = new();
        public List<string> MaterialNames = new();
    }

    public static Result Import(string objText, string name = "Mesh") => Import(objText, name, null);

    /// <summary>Imports an OBJ applying the model import settings (scale factor, normal mode, tangent generation).</summary>
    public static Result Import(string objText, string name, ModelImportSettings settings)
    {
        settings ??= new ModelImportSettings();
        float scale = Mathf.Abs(settings.Scale) < 1e-6f ? 1f : settings.Scale;
        bool calcNormals = settings.Normals == ModelNormalMode.Calculate;
        var positions = new List<Vector3>();
        var uvs = new List<Vector2>();
        var normals = new List<Vector3>();
        var verts = new List<Vertex>();
        var indices = new List<uint>();
        var subMeshes = new List<SubMesh>();
        var matNames = new List<string>();
        var matLibs = new List<string>();
        string currentObject = "";
        int subStart = 0;
        bool hadNormals = false;

        var map = new Dictionary<(int, int, int), uint>();
        var ci = CultureInfo.InvariantCulture;

        uint GetVertex(int pi, int ti, int ni)
        {
            var key = (pi, ti, ni);
            if (map.TryGetValue(key, out uint existing)) return existing;
            Vector3 p = pi >= 0 && pi < positions.Count ? positions[pi] : Vector3.zero;
            Vector2 uv = ti >= 0 && ti < uvs.Count ? uvs[ti] : Vector2.zero;
            Vector3 n = ni >= 0 && ni < normals.Count ? normals[ni] : Vector3.zero;
            uint id = (uint)verts.Count;
            verts.Add(new Vertex(p, n, new Vector4(1, 0, 0, 1), new Vector2(uv.x, 1f - uv.y)));
            map[key] = id;
            return id;
        }

        void FlushSub()
        {
            int count = indices.Count - subStart;
            if (count > 0) subMeshes.Add(new SubMesh { IndexStart = subStart, IndexCount = count, Name = currentObject });
            subStart = indices.Count;
        }

        var lines = objText.Split('\n');
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            switch (parts[0])
            {
                case "v":
                    if (parts.Length >= 4) positions.Add(new Vector3(ParseF(parts[1]), ParseF(parts[2]), ParseF(parts[3])) * scale);
                    break;
                case "vt":
                    if (parts.Length >= 3) uvs.Add(new Vector2(ParseF(parts[1]), ParseF(parts[2])));
                    break;
                case "vn":
                    // "Calculate" normal mode ignores the file normals; they are recomputed after all faces are known
                    if (parts.Length >= 4 && !calcNormals) { normals.Add(new Vector3(ParseF(parts[1]), ParseF(parts[2]), ParseF(parts[3]))); hadNormals = true; }
                    break;
                case "o":
                case "g":
                    FlushSub();
                    currentObject = parts.Length > 1 ? parts[1] : "";
                    break;
                case "usemtl":
                    if (parts.Length > 1) matNames.Add(parts[1]);
                    break;
                case "mtllib":
                    if (parts.Length > 1) matLibs.Add(parts[1]);
                    break;
                case "f":
                    {
                        int n = parts.Length - 1;
                        if (n < 3) break;
                        var face = new uint[n];
                        for (int i = 0; i < n; i++)
                        {
                            var toks = parts[i + 1].Split('/');
                            int pi = ParseIndex(toks.Length > 0 ? toks[0] : "", positions.Count);
                            int ti = toks.Length > 1 && toks[1].Length > 0 ? ParseIndex(toks[1], uvs.Count) : -1;
                            int ni = toks.Length > 2 && toks[2].Length > 0 ? ParseIndex(toks[2], normals.Count) : -1;
                            face[i] = GetVertex(pi, ti, ni);
                        }
                        for (int i = 1; i < n - 1; i++) { indices.Add(face[0]); indices.Add(face[i]); indices.Add(face[i + 1]); }
                        break;
                    }
            }
        }
        FlushSub();

        var mesh = new MeshData
        {
            Name = string.IsNullOrEmpty(name) ? "Mesh" : name,
            Vertices = verts.ToArray(),
            Indices = indices.ToArray(),
        };
        if (!hadNormals || calcNormals) mesh.RecalculateNormals();
        if (settings.GenerateTangents) mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        mesh.SubMeshes.AddRange(subMeshes);
        return new Result { Mesh = mesh, MaterialLibraries = matLibs, MaterialNames = matNames };
    }

    static float ParseF(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;
    static int ParseIndex(string s, int count)
    {
        if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) return -1;
        return i < 0 ? count + i : i - 1;
    }
}
