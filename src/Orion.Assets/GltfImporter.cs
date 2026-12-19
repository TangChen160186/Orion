using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orion.Assets;

/// <summary>A texture asset generated while importing a glTF model: an image extracted from the source file (PNG) or a
/// channel-packed ORM composite. Embedded materials reference it as "$gltf:&lt;Key&gt;"; the AssetDatabase replaces these
/// placeholders with deterministic GUIDs after writing the PNG + .meta files next to the model.</summary>
public sealed class GltfTextureOutput
{
    public string Key = "";
    public string FileName = "";
    public byte[] Png = Array.Empty<byte>();
    public TextureImportSettings Settings = new();
    public int SourceImage = -1;
    public string Role = "";
}

public sealed class GltfImportResult
{
    public MeshData Mesh = new();
    public List<SkeletonBone> Bones = new();
    public List<MaterialData> Materials = new();
    public List<AnimationClipData> Clips = new();
    /// <summary>Texture assets to write next to the model (materials reference them via "$gltf:Key" placeholders).</summary>
    public List<GltfTextureOutput> Textures = new();
    public List<string> Warnings = new();
    public int PaletteCount;
    public int NodeCount;
    public int MeshCount;
    public int SkippedChannels;
}

/// <summary>
/// glTF 2.0 importer (.glb binary container and .gltf JSON with embedded / external buffers). Supports node hierarchies, triangle
/// meshes with multiple primitives/materials, skins (JOINTS_0 / WEIGHTS_0 + inverse bind matrices) and skeletal animations
/// (translation / rotation / scale channels with LINEAR, STEP and CUBICSPLINE interpolation).
/// All mesh parts are merged into one skinned mesh (per-material sub-meshes); rigid parts are bound to their owning node.
/// Morph targets and PNG / JPEG textures (embedded bufferView, data: URI or external files) are imported; occlusion + metallicRoughness
/// maps are packed into an ORM texture. Embedded JPEG images are transcoded to PNG next to the model; non-triangle primitives and
/// TEXCOORD_1+ are not imported (reported as warnings).
/// </summary>
public static class GltfImporter
{
    public static bool IsGltfExtension(string ext) => ext is ".glb" or ".gltf";

    public static GltfImportResult Import(string filePath, string name, ModelImportSettings settings = null)
    {
        settings ??= new ModelImportSettings();
        float scale = Mathf.Abs(settings.Scale) < 1e-6f ? 1f : settings.Scale;
        var doc = GltfDoc.Load(filePath);
        var res = new GltfImportResult();
        var j = doc.J;

        // ---------------------------------------------------------------- nodes
        var nodes = new List<GNode>();
        if (j["nodes"] is JsonArray na)
        {
            for (int i = 0; i < na.Count; i++)
            {
                var no = na[i] as JsonObject ?? new JsonObject();
                var n = new GNode { Index = i, Name = SanitizeName((string)no["name"], "Node" + i) };
                if (no["mesh"] != null) n.Mesh = (int)no["mesh"];
                if (no["skin"] != null) n.Skin = (int)no["skin"];
                if (no["matrix"] is JsonArray mtx && mtx.Count >= 16)
                {
                    Matrix4x4 m = default;
                    float[] v = new float[16];
                    for (int k = 0; k < 16; k++) v[k] = (float)mtx[k];
                    m.m0 = v[0]; m.m1 = v[1]; m.m2 = v[2]; m.m3 = v[3];
                    m.m4 = v[4]; m.m5 = v[5]; m.m6 = v[6]; m.m7 = v[7];
                    m.m8 = v[8]; m.m9 = v[9]; m.m10 = v[10]; m.m11 = v[11];
                    m.m12 = v[12]; m.m13 = v[13]; m.m14 = v[14]; m.m15 = v[15];
                    DecomposeMatrix(m, out n.T, out n.R, out n.S);
                }
                else
                {
                    if (no["translation"] is JsonArray t && t.Count >= 3) n.T = new Vector3((float)t[0], (float)t[1], (float)t[2]);
                    if (no["rotation"] is JsonArray r && r.Count >= 4) n.R = new Quaternion((float)r[0], (float)r[1], (float)r[2], (float)r[3]).normalized;
                    if (no["scale"] is JsonArray s && s.Count >= 3) n.S = new Vector3((float)s[0], (float)s[1], (float)s[2]);
                }
                if (no["children"] is JsonArray ch)
                {
                    n.Children = new int[ch.Count];
                    for (int k = 0; k < ch.Count; k++) n.Children[k] = (int)ch[k];
                }
                nodes.Add(n);
            }
            // resolve parent links after every node exists (children may reference nodes defined later)
            for (int i = 0; i < nodes.Count; i++)
                foreach (int c in nodes[i].Children)
                    if (c >= 0 && c < nodes.Count) nodes[c].Parent = i;
        }
        res.NodeCount = nodes.Count;
        if (nodes.Count == 0) { res.Warnings.Add("glTF has no nodes."); return res; }

        // scene roots
        var roots = new List<int>();
        if (j["scenes"] is JsonArray scenes)
        {
            int si = j["scene"] != null ? (int)j["scene"] : 0;
            if (si >= 0 && si < scenes.Count && scenes[si]?["nodes"] is JsonArray rn)
                foreach (var x in rn) { int ri = (int)x; if (ri >= 0 && ri < nodes.Count) roots.Add(ri); }
        }
        if (roots.Count == 0)
            for (int i = 0; i < nodes.Count; i++) if (nodes[i].Parent < 0) roots.Add(i);

        // ---------------------------------------------------------------- skeleton = depth-first pre-order of all scene nodes
        var boneIndexByNode = new int[nodes.Count];
        Array.Fill(boneIndexByNode, -1);
        var bones = res.Bones;
        var bonePaths = new List<string>();
        var boneNodeIndex = new List<int>();
        var localPosScaled = new List<Vector3>();
        // dedupe sibling names so Transform.Find paths stay unambiguous
        var childNameCount = new Dictionary<string, int>();
        var visited = new bool[nodes.Count];

        void Visit(int ni, int parentBone)
        {
            if (ni < 0 || ni >= nodes.Count || visited[ni]) return;
            visited[ni] = true;
            var n = nodes[ni];
            var b = new SkeletonBone { Name = n.Name, Parent = parentBone, LocalRotation = n.R, LocalScale = n.S };
            Vector3 scaledT = n.T * scale;
            b.LocalPosition = scaledT;
            int bi = bones.Count;
            boneIndexByNode[ni] = bi;
            bones.Add(b);
            localPosScaled.Add(scaledT);
            boneNodeIndex.Add(ni);
            bonePaths.Add(parentBone >= 0 ? bonePaths[parentBone] + "/" + n.Name : n.Name);
            foreach (int c in n.Children) Visit(c, bi);
        }
        foreach (int r in roots) Visit(r, -1);
        // nodes not reachable from the scene: ignore (still counted in res.NodeCount)

        // ---------------------------------------------------------------- local / world matrices (bind pose, scaled)
        var boneWorld = new Matrix4x4[bones.Count];
        var boneLocal = new Matrix4x4[bones.Count];
        for (int b = 0; b < bones.Count; b++)
        {
            var bone = bones[b];
            boneLocal[b] = Matrix4x4.TRS(localPosScaled[b], bone.LocalRotation, bone.LocalScale);
            boneWorld[b] = bone.Parent >= 0 ? boneWorld[bone.Parent] * boneLocal[b] : boneLocal[b];
        }
        for (int b = 0; b < bones.Count; b++) bones[b].InverseBind = boneWorld[b].Inverse();

        // ---------------------------------------------------------------- skins
        var skinJoints = new List<int[]>();     // glTF node indices
        if (j["skins"] is JsonArray ska)
        {
            foreach (var sn in ska)
            {
                var so = sn as JsonObject;
                var list = new List<int>();
                if (so?["joints"] is JsonArray jn) foreach (var x in jn) list.Add((int)x);
                // inverseBindMatrices are validated for presence but the importer derives IBM' = inverse(bind world) which is
                // mathematically identical (IBM_gltf * inverse(meshNodeBindWorld)) and independent of the mesh node transform.
                if (so?["inverseBindMatrices"] == null && list.Count > 0)
                    res.Warnings.Add("Skin has no inverseBindMatrices; using the bind pose hierarchy.");
                skinJoints.Add(list.ToArray());
            }
        }

        // ---------------------------------------------------------------- palette slots: all skin joints + all mesh nodes
        var used = new bool[bones.Count];
        foreach (var joints in skinJoints)
            foreach (int jn in joints) { int b = jn >= 0 && jn < boneIndexByNode.Length ? boneIndexByNode[jn] : -1; if (b >= 0) used[b] = true; }
        for (int b = 0; b < bones.Count; b++) if (nodes[boneNodeIndex[b]].Mesh >= 0) used[b] = true;
        int palette = 0;
        for (int b = 0; b < bones.Count; b++) if (used[b]) bones[b].BindIndex = palette++;
        res.PaletteCount = palette;

        // ---------------------------------------------------------------- materials + textures (compact: only those referenced by primitives)
        var gltfMaterials = j["materials"] as JsonArray;
        var compactIndex = new Dictionary<int, int>();   // gltf material index (-1 = default) -> result material index
        var materials = res.Materials;
        var gltfTextures = j["textures"] as JsonArray;
        var gltfSamplers = j["samplers"] as JsonArray;
        var texOutByKey = new Dictionary<string, GltfTextureOutput>(StringComparer.Ordinal);
        var usedTexFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnedOnce = new HashSet<string>(StringComparer.Ordinal);
        var usedMatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void WarnOnce(string msg) { if (warnedOnce.Add(msg)) res.Warnings.Add(msg); }

        TextureImportSettings SamplerSettings(int gltfSampler, TextureType type)
        {
            var s = new TextureImportSettings
            {
                Type = type,
                // imported ORM / mask data stays uncompressed RGBA8 so roughness/metallic channels are lossless (BC7 arrives later)
                Compression = type == TextureType.LinearData ? TextureCompressionMode.None : TextureCompressionMode.Auto,
                MaxSize = 2048, GenerateMipmaps = true, AnisoLevel = 4, Wrap = TextureWrapMode.Repeat, Filter = TextureFilterMode.Trilinear
            };
            if (gltfSampler >= 0 && gltfSamplers != null && gltfSampler < gltfSamplers.Count && gltfSamplers[gltfSampler] is JsonObject so)
            {
                int MapWrap(int w) => w switch { 33071 => (int)TextureWrapMode.Clamp, 33648 => (int)TextureWrapMode.Mirror, _ => (int)TextureWrapMode.Repeat };
                int ws = so["wrapS"] != null ? MapWrap((int)so["wrapS"]) : 0;
                int wt = so["wrapT"] != null ? MapWrap((int)so["wrapT"]) : 0;
                if (ws != wt) WarnOnce($"glTF sampler #{gltfSampler} uses different wrapS/wrapT; the texture import has a single wrap mode (Clamp wins).");
                s.Wrap = (TextureWrapMode)(ws == wt ? ws : (ws == (int)TextureWrapMode.Clamp || wt == (int)TextureWrapMode.Clamp ? (int)TextureWrapMode.Clamp : ws));
                int mag = so["magFilter"] != null ? (int)so["magFilter"] : 9729;
                int min = so["minFilter"] != null ? (int)so["minFilter"] : 9987;
                if (mag == 9728) s.Filter = TextureFilterMode.Point;
                else if (min == 9986 || min == 9987) s.Filter = TextureFilterMode.Trilinear;
                else s.Filter = TextureFilterMode.Bilinear;
            }
            return s;
        }

        bool ResolveTextureRef(JsonObject texRef, out int imageIndex, out int samplerIndex, out int texCoord)
        {
            imageIndex = -1; samplerIndex = -1; texCoord = 0;
            if (texRef == null) return false;
            int ti = texRef["index"] != null ? (int)texRef["index"] : -1;
            if (ti < 0 || gltfTextures == null || ti >= gltfTextures.Count || gltfTextures[ti] is not JsonObject to) return false;
            if (to["source"] == null) return false;
            imageIndex = (int)to["source"];
            samplerIndex = to["sampler"] != null ? (int)to["sampler"] : -1;
            texCoord = texRef["texCoord"] != null ? (int)texRef["texCoord"] : 0;
            if (texRef["extensions"]?["KHR_texture_transform"]?["texCoord"] != null)
                texCoord = (int)texRef["extensions"]["KHR_texture_transform"]["texCoord"];
            return true;
        }

        static bool IsPng(byte[] raw) => raw != null && raw.Length >= 8 && raw[0] == 0x89 && raw[1] == 0x50 && raw[2] == 0x4E && raw[3] == 0x47;
        static bool IsJpeg(byte[] raw) => raw != null && raw.Length >= 3 && raw[0] == 0xFF && raw[1] == 0xD8 && raw[2] == 0xFF;

        byte[] DecodeImageRgba(int imageIndex, out int w, out int h, out string error)
        {
            w = 0; h = 0; error = null;
            byte[] raw = doc.ReadImage(imageIndex, out string mime, out _);
            if (raw == null || raw.Length == 0) { error = $"image #{imageIndex} is missing or unreadable"; return null; }
            if (!IsPng(raw) && !IsJpeg(raw)) { error = $"image #{imageIndex} is neither PNG nor JPEG ({(string.IsNullOrEmpty(mime) ? "unknown format" : mime)}); texture skipped"; return null; }
            try { var (pw, ph, rgba) = IsPng(raw) ? PngCodec.Decode(raw) : JpegCodec.Decode(raw); w = pw; h = ph; return rgba; }
            catch (Exception ex) { error = $"image #{imageIndex} decode failed: {ex.Message}"; return null; }
        }

        // Returns the material placeholder for a texture slot: "$ext:<guid>" when the image is an external PNG already tracked as a
        // project asset (referenced directly, no copy) or "$gltf:<key>" for an extracted copy written next to the model.
        var imgCache = new Dictionary<int, string>(); // imageIndex*2 + normalRole -> placeholder ("" = failed)
        string ExtractImageTexture(int imageIndex, int samplerIndex, TextureType type, string role)
        {
            int ck = imageIndex * 2 + (type == TextureType.NormalMap ? 1 : 0);
            if (imgCache.TryGetValue(ck, out var cached)) return cached.Length == 0 ? null : cached;
            string placeholder;
            if (doc.TryGetImageFile(imageIndex, out string extFull))
            {
                byte[] head = ReadHead(extFull);
                if (!IsPng(head) && !IsJpeg(head)) { WarnOnce($"image #{imageIndex} is not a PNG / JPEG; texture skipped."); imgCache[ck] = ""; return null; }
                string extGuid = AssetDatabase.ExternalAssetGuid(extFull, type);
                if (!string.IsNullOrEmpty(extGuid)) { placeholder = "$ext:" + extGuid; imgCache[ck] = placeholder; return placeholder; }
            }
            string key = $"img{imageIndex}_{(type == TextureType.NormalMap ? "n" : "c")}";
            if (texOutByKey.ContainsKey(key)) { placeholder = "$gltf:" + key; imgCache[ck] = placeholder; return placeholder; }
            byte[] raw = doc.ReadImage(imageIndex, out string mime, out _);
            if (raw == null || raw.Length == 0) { WarnOnce($"image #{imageIndex} is missing or unreadable; texture skipped."); imgCache[ck] = ""; return null; }
            byte[] pngBytes;
            if (IsPng(raw)) pngBytes = raw;
            else if (IsJpeg(raw))
            {
                try
                {
                    var (jw, jh, jrgba) = JpegCodec.Decode(raw);
                    pngBytes = PngCodec.Encode(jw, jh, jrgba); // embedded JPEG textures are transcoded to PNG next to the model
                }
                catch (Exception ex) { WarnOnce($"image #{imageIndex} JPEG decode failed: {ex.Message}; texture skipped."); imgCache[ck] = ""; return null; }
            }
            else
            {
                WarnOnce($"image #{imageIndex} is not a PNG / JPEG ({(string.IsNullOrEmpty(mime) ? "unknown format" : mime)}); texture skipped.");
                imgCache[ck] = ""; return null;
            }
            string baseName = SanitizeName(doc.ImageName(imageIndex), "image" + imageIndex);
            string fileBase = baseName; int dup = 2;
            while (!usedTexFiles.Add(fileBase + ".png")) fileBase = baseName + "_" + (dup++);
            var output = new GltfTextureOutput { Key = key, FileName = fileBase + ".png", Png = pngBytes, Settings = SamplerSettings(samplerIndex, type), SourceImage = imageIndex, Role = role };
            texOutByKey[key] = output; res.Textures.Add(output);
            placeholder = "$gltf:" + key; imgCache[ck] = placeholder; return placeholder;
        }

        static byte[] ReadHead(string path)
        {
            try { using var fs = File.OpenRead(path); var b = new byte[8]; int n = fs.Read(b, 0, 8); return n == 8 ? b : Array.Empty<byte>(); }
            catch { return Array.Empty<byte>(); }
        }

        string ExtractOrmTexture(JsonObject mrRef, JsonObject occRef, float roughFactor, float metalFactor, int materialIndex, string materialName, int fallbackSampler)
        {
            int mrImg = -1, occImg = -1, sampler = fallbackSampler;
            if (mrRef != null && ResolveTextureRef(mrRef, out var mi, out var ms, out _)) { mrImg = mi; sampler = ms; }
            if (occRef != null && ResolveTextureRef(occRef, out var oi, out var os, out _)) { occImg = oi; if (mrImg < 0) sampler = os; }
            if (mrImg < 0 && occImg < 0) return null;
            byte[] mrRgba = null, occRgba = null; int w = 0, h = 0;
            if (mrImg >= 0)
            {
                mrRgba = DecodeImageRgba(mrImg, out int mw, out int mh, out string merr);
                if (mrRgba == null) { WarnOnce($"Material '{materialName}': {merr}; roughness/metallic texture skipped."); mrImg = -1; }
                else { w = mw; h = mh; }
            }
            if (occImg >= 0)
            {
                if (mrImg >= 0 && occImg == mrImg && mrRgba != null) occRgba = mrRgba;
                else
                {
                    occRgba = DecodeImageRgba(occImg, out int ow, out int oh, out string oerr);
                    if (occRgba == null) { WarnOnce($"Material '{materialName}': {oerr}; occlusion texture skipped."); occImg = -1; }
                    else if (mrRgba != null && (ow != w || oh != h)) { WarnOnce($"Material '{materialName}': occlusion and metallicRoughness textures differ in size; occlusion ignored."); occRgba = null; occImg = -1; }
                    else if (mrRgba == null) { w = ow; h = oh; }
                }
            }
            if (mrRgba == null && occRgba == null) return null;
            // Channel packing: R = AO, G = roughness * roughnessFactor, B = metallic * metallicFactor, A = 1
            var packed = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                packed[i * 4] = occRgba != null ? occRgba[i * 4] : (byte)255;
                packed[i * 4 + 1] = (byte)Math.Clamp((int)MathF.Round((mrRgba != null ? mrRgba[i * 4 + 1] : 255) * roughFactor), 0, 255);
                packed[i * 4 + 2] = (byte)Math.Clamp((int)MathF.Round((mrRgba != null ? mrRgba[i * 4 + 2] : 255) * metalFactor), 0, 255);
                packed[i * 4 + 3] = 255;
            }
            string key = "orm" + materialIndex;
            string baseName = SanitizeName(materialName, "Material" + materialIndex) + "_ORM";
            string fileBase = baseName; int dup = 2;
            while (!usedTexFiles.Add(fileBase + ".png")) fileBase = baseName + "_" + (dup++);
            var settings = new TextureImportSettings { Type = TextureType.LinearData, Compression = TextureCompressionMode.None, MaxSize = 2048, GenerateMipmaps = true, Wrap = TextureWrapMode.Repeat, Filter = TextureFilterMode.Trilinear, AnisoLevel = 4 };
            var output = new GltfTextureOutput { Key = key, FileName = fileBase + ".png", Png = PngCodec.Encode(w, h, packed), Settings = settings, SourceImage = mrImg >= 0 ? mrImg : occImg, Role = "ORM" };
            texOutByKey[key] = output; res.Textures.Add(output);
            return key;
        }

        void ApplyBaseColorTransform(MaterialData md, JsonObject texRef, string materialName)
        {
            if (texRef?["extensions"]?["KHR_texture_transform"] is not JsonObject tt) return;
            var scale = new Vector2(1f, 1f); var offset = Vector2.zero; float rot = 0f;
            if (tt["scale"] is JsonArray sa && sa.Count >= 2) scale = new Vector2((float)sa[0], (float)sa[1]);
            if (tt["offset"] is JsonArray oa && oa.Count >= 2) offset = new Vector2((float)oa[0], (float)oa[1]);
            if (tt["rotation"] != null) rot = (float)tt["rotation"];
            md.Tiling = scale; md.Offset = offset;
            if (MathF.Abs(rot) > 1e-4f) WarnOnce($"Material '{materialName}': KHR_texture_transform rotation is not supported (ignored).");
        }

        MaterialData ConvertGltfMaterial(JsonObject m, int index)
        {
            var md = new MaterialData { Name = SanitizeName((string)m["name"], "Material" + index) };
            string nameBase = md.Name; int nameN = 2;
            while (!usedMatNames.Add(md.Name)) md.Name = nameBase + " (" + nameN++ + ")";
            var pbr = m["pbrMetallicRoughness"] as JsonObject;
            if (pbr?["baseColorFactor"] is JsonArray bc && bc.Count >= 4)
                md.AlbedoColor = new Color(LinearToSrgb((float)bc[0]), LinearToSrgb((float)bc[1]), LinearToSrgb((float)bc[2]), (float)bc[3]);
            float metallicFactor = pbr?["metallicFactor"] != null ? (float)pbr["metallicFactor"] : 1f;
            float roughnessFactor = pbr?["roughnessFactor"] != null ? (float)pbr["roughnessFactor"] : 1f;
            md.Metallic = metallicFactor;
            md.Smoothness = Mathf.Clamp01(1f - roughnessFactor);
            if (m["doubleSided"] != null) md.DoubleSided = (bool)m["doubleSided"];
            string alphaMode = (string)m["alphaMode"] ?? "OPAQUE";
            if (alphaMode == "BLEND") md.RenderingMode = "Transparent";
            else if (alphaMode == "MASK")
            {
                md.RenderingMode = "Cutout";
                md.AlphaCutoff = m["alphaCutoff"] != null ? Mathf.Clamp((float)m["alphaCutoff"], 0.001f, 0.999f) : 0.5f;
            }
            if (m["extensions"]?["KHR_materials_unlit"] != null)
                WarnOnce($"Material '{md.Name}': KHR_materials_unlit is not supported yet; imported as a PBR material.");
            int baseSampler = -1;
            // ---- base colour texture (sRGB)
            if (pbr?["baseColorTexture"] is JsonObject bt && ResolveTextureRef(bt, out int bImg, out int bSam, out int bUv))
            {
                baseSampler = bSam;
                if (bUv > 0) WarnOnce($"Material '{md.Name}': baseColorTexture uses TEXCOORD_{bUv}; only TEXCOORD_0 is imported (using UV0).");
                string texRefOut = ExtractImageTexture(bImg, bSam, TextureType.Default, "baseColor");
                if (texRefOut != null) md.AlbedoMap = texRefOut;
                ApplyBaseColorTransform(md, bt, md.Name);
            }
            // ---- normal texture (linear, tangent space; BC5 via normal-map import type)
            if (m["normalTexture"] is JsonObject nt && ResolveTextureRef(nt, out int nImg, out int nSam, out int nUv))
            {
                if (nUv > 0) WarnOnce($"Material '{md.Name}': normalTexture uses TEXCOORD_{nUv}; only TEXCOORD_0 is imported (using UV0).");
                string texRefOut = ExtractImageTexture(nImg, nSam, TextureType.NormalMap, "normal");
                if (texRefOut != null)
                {
                    md.NormalMap = texRefOut;
                    if (nt["scale"] != null) md.NormalScale = (float)nt["scale"];
                }
                if (nt["extensions"]?["KHR_texture_transform"] != null) WarnOnce($"Material '{md.Name}': KHR_texture_transform on normalTexture is ignored (single UV transform per material).");
            }
            // ---- emissive texture (sRGB) + factor * KHR_materials_emissive_strength
            if (m["emissiveTexture"] is JsonObject et && ResolveTextureRef(et, out int eImg, out int eSam, out int eUv))
            {
                if (eUv > 0) WarnOnce($"Material '{md.Name}': emissiveTexture uses TEXCOORD_{eUv}; only TEXCOORD_0 is imported (using UV0).");
                string texRefOut = ExtractImageTexture(eImg, eSam, TextureType.Default, "emissive");
                if (texRefOut != null) md.EmissiveMap = texRefOut;
                if (et["extensions"]?["KHR_texture_transform"] != null) WarnOnce($"Material '{md.Name}': KHR_texture_transform on emissiveTexture is ignored (single UV transform per material).");
            }
            float er = 0f, eg = 0f, eb = 0f;
            if (m["emissiveFactor"] is JsonArray em && em.Count >= 3) { er = (float)em[0]; eg = (float)em[1]; eb = (float)em[2]; }
            if (er + eg + eb > 1e-4f)
            {
                float strength = 1f;
                if (m["extensions"]?["KHR_materials_emissive_strength"]?["emissiveStrength"] != null)
                    strength = (float)m["extensions"]["KHR_materials_emissive_strength"]["emissiveStrength"];
                md.EmissionColor = new Color(LinearToSrgb(er), LinearToSrgb(eg), LinearToSrgb(eb));
                md.EmissionIntensity = strength;
            }
            // ---- occlusion + metallicRoughness -> packed ORM texture (factors are baked into G/B because the PBR shader uses the map values directly)
            var mrRef = pbr?["metallicRoughnessTexture"] as JsonObject;
            var occRef = m["occlusionTexture"] as JsonObject;
            if (mrRef != null || occRef != null)
            {
                if (mrRef?["extensions"]?["KHR_texture_transform"] != null || occRef?["extensions"]?["KHR_texture_transform"] != null)
                    WarnOnce($"Material '{md.Name}': KHR_texture_transform on occlusion/metallicRoughness is ignored.");
                if (mrRef != null && ResolveTextureRef(mrRef, out _, out _, out int mUv) && mUv > 0)
                    WarnOnce($"Material '{md.Name}': metallicRoughnessTexture uses TEXCOORD_{mUv}; only TEXCOORD_0 is imported (using UV0).");
                if (occRef != null && ResolveTextureRef(occRef, out _, out _, out int oUv) && oUv > 0)
                    WarnOnce($"Material '{md.Name}': occlusionTexture uses TEXCOORD_{oUv}; only TEXCOORD_0 is imported (using UV0).");
                string ormKey = ExtractOrmTexture(mrRef, occRef, roughnessFactor, metallicFactor, index, md.Name, baseSampler);
                if (ormKey != null) md.OrmMap = "$gltf:" + ormKey;
            }
            if (occRef != null && occRef["strength"] != null) md.OcclusionStrength = Mathf.Clamp01((float)occRef["strength"]);
            return md;
        }

        int MaterialSlot(int gltfMat)
        {
            int key = gltfMat;
            if (compactIndex.TryGetValue(key, out int slot)) return slot;
            MaterialData md;
            if (gltfMat >= 0 && gltfMaterials != null && gltfMat < gltfMaterials.Count && gltfMaterials[gltfMat] is JsonObject mo)
                md = ConvertGltfMaterial(mo, gltfMat);
            else md = new MaterialData { Name = "Default", AlbedoColor = new Color(0.75f, 0.75f, 0.78f, 1f) };
            slot = materials.Count;
            materials.Add(md);
            compactIndex[key] = slot;
            return slot;
        }

        // ---------------------------------------------------------------- meshes
        var meshDefs = j["meshes"] as JsonArray;
        // grow per-material vertex / index lists lazily
        var matVerts = new List<List<Vertex>>();
        var matIdx = new List<List<uint>>();
        // Morph targets are merged globally by name across mesh parts (vertices without a target get zero deltas).
        var morphNames = new List<string>();
        var morphLookup = new Dictionary<string, int>(StringComparer.Ordinal);
        var matMorphPos = new List<List<Vector3>[]>();
        var matMorphNrm = new List<List<Vector3>[]>();
        void FitSlotMorphs(int slot)
        {
            int old = matMorphPos[slot].Length;
            if (old >= morphNames.Count) return;
            var np = new List<Vector3>[morphNames.Count];
            var nn = new List<Vector3>[morphNames.Count];
            for (int m = 0; m < morphNames.Count; m++)
            {
                if (m < old) { np[m] = matMorphPos[slot][m]; nn[m] = matMorphNrm[slot][m]; }
                else
                {
                    np[m] = new List<Vector3>(); nn[m] = new List<Vector3>();
                    int fill = matVerts[slot].Count;
                    for (int k = 0; k < fill; k++) { np[m].Add(Vector3.zero); nn[m].Add(Vector3.zero); }
                }
            }
            matMorphPos[slot] = np; matMorphNrm[slot] = nn;
        }
        int EnsureMorph(string name)
        {
            if (morphLookup.TryGetValue(name, out int idx)) return idx;
            idx = morphNames.Count; morphNames.Add(name); morphLookup[name] = idx;
            for (int s = 0; s < matVerts.Count; s++) FitSlotMorphs(s);
            return idx;
        }
        void EnsureSlot(int slot)
        {
            while (matVerts.Count <= slot)
            {
                matVerts.Add(new List<Vertex>()); matIdx.Add(new List<uint>());
                matMorphPos.Add(Array.Empty<List<Vector3>>()); matMorphNrm.Add(Array.Empty<List<Vector3>>());
            }
            FitSlotMorphs(slot);
        }
        int meshNodes = 0;
        bool hadUv = false, hadTangent = false, anyVertex = false;
        for (int b = 0; b < bones.Count; b++)
        {
            int ni = boneNodeIndex[b];
            var node = nodes[ni];
            if (node.Mesh < 0 || meshDefs == null || node.Mesh >= meshDefs.Count) continue;
            if (meshDefs[node.Mesh] is not JsonObject meshObj) continue;
            if (meshObj["primitives"] is not JsonArray prims) continue;
            meshNodes++;
            Matrix4x4 world = boneWorld[b];
            Matrix4x4 normalMat = world.Inverse().Transposed();
            int[] skinJointsForNode = node.Skin >= 0 && node.Skin < skinJoints.Count ? skinJoints[node.Skin] : null;
            var rigidBone = bones[b];

            foreach (var pn in prims)
            {
                if (pn is not JsonObject prim) continue;
                int mode = prim["mode"] != null ? (int)prim["mode"] : 4;
                if (mode != 4) { res.Warnings.Add($"Skipped non-triangle primitive (mode {mode}) in mesh '{meshObj["name"]}'."); continue; }
                if (prim["attributes"] is not JsonObject attrs || attrs["POSITION"] == null) continue;
                int posAcc = (int)attrs["POSITION"];
                float[] pos = doc.ReadFloats(posAcc);
                int vcount = pos.Length / 3;
                if (vcount == 0) continue;
                float[] normals = attrs["NORMAL"] != null ? doc.ReadFloats((int)attrs["NORMAL"]) : null;
                if (normals != null && normals.Length < vcount * 3) normals = null;
                float[] uvs = attrs["TEXCOORD_0"] != null ? doc.ReadFloats((int)attrs["TEXCOORD_0"]) : null;
                if (uvs != null && uvs.Length < vcount * 2) uvs = null;
                if (uvs != null) hadUv = true;
                float[] tangents = attrs["TANGENT"] != null ? doc.ReadFloats((int)attrs["TANGENT"]) : null;
                if (tangents != null && tangents.Length < vcount * 4) tangents = null;
                if (tangents != null) hadTangent = true;
                int[] joints = attrs["JOINTS_0"] != null ? doc.ReadInts((int)attrs["JOINTS_0"]) : null;
                if (joints != null && joints.Length < vcount * 4) joints = null;
                float[] weights = attrs["WEIGHTS_0"] != null ? doc.ReadFloats((int)attrs["WEIGHTS_0"]) : null;
                if (weights != null && weights.Length < vcount * 4) weights = null;

                int[] indices = prim["indices"] != null ? doc.ReadInts((int)prim["indices"]) : null;
                int icount = indices != null ? indices.Length : vcount;
                int triCount = icount - icount % 3;
                if (triCount <= 0) continue;

                int gltfMat = prim["material"] != null ? (int)prim["material"] : -1;
                int slot = MaterialSlot(gltfMat);
                EnsureSlot(slot);
                var vl = matVerts[slot];
                var il = matIdx[slot];
                uint baseVertex = (uint)vl.Count;
                anyVertex = true;

                // morph targets (blend shapes) of this primitive: register names globally, then read delta accessors
                var primMorphGlobals = new List<int>();
                var primMorphPos = new List<float[]>();
                var primMorphNrm = new List<float[]>();
                if (prim["targets"] is JsonArray targs && targs.Count > 0)
                {
                    string[] tnames = null;
                    if (meshObj["extras"] is JsonObject mex && mex["targetNames"] is JsonArray tnArr)
                    {
                        tnames = new string[tnArr.Count];
                        for (int k = 0; k < tnArr.Count; k++) tnames[k] = (string)tnArr[k] ?? "";
                    }
                    for (int ti = 0; ti < targs.Count; ti++)
                    {
                        if (targs[ti] is not JsonObject tgt) continue;
                        float[] tpos = tgt["POSITION"] != null ? doc.ReadFloats((int)tgt["POSITION"]) : null;
                        if (tpos == null || tpos.Length < vcount * 3) continue;
                        float[] tnrm = tgt["NORMAL"] != null ? doc.ReadFloats((int)tgt["NORMAL"]) : null;
                        if (tnrm != null && tnrm.Length < vcount * 3) tnrm = null;
                        string tname = tnames != null && ti < tnames.Length && !string.IsNullOrWhiteSpace(tnames[ti]) ? tnames[ti] : "Morph_" + ti;
                        primMorphGlobals.Add(EnsureMorph(tname));
                        primMorphPos.Add(tpos);
                        primMorphNrm.Add(tnrm);
                    }
                    FitSlotMorphs(slot);
                }
                var globalToPrim = new int[morphNames.Count];
                for (int g = 0; g < globalToPrim.Length; g++) globalToPrim[g] = -1;
                for (int k = 0; k < primMorphGlobals.Count; k++) globalToPrim[primMorphGlobals[k]] = k;

                for (int i = 0; i < vcount; i++)
                {
                    Vector3 lp = new(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
                    Vector3 wp = world.MultiplyPoint3x4(lp);
                    Vector3 wn = Vector3.up;
                    if (normals != null)
                    {
                        Vector3 ln = new(normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]);
                        Vector3 t = normalMat.MultiplyVector(ln);
                        float m = t.magnitude;
                        wn = m > 1e-8f ? t / m : Vector3.up;
                    }
                    Vector4 wt = Vector4.zero;
                    if (tangents != null)
                    {
                        Vector3 lt = new(tangents[i * 4], tangents[i * 4 + 1], tangents[i * 4 + 2]);
                        Vector3 t = world.MultiplyVector(lt);
                        float m = t.magnitude;
                        if (m > 1e-8f) wt = new Vector4(t.x / m, t.y / m, t.z / m, tangents[i * 4 + 3]);
                    }
                    Vector2 uv = uvs != null ? new Vector2(uvs[i * 2], uvs[i * 2 + 1]) : Vector2.zero;

                    Vector4 j4 = new(rigidBone.BindIndex, 0, 0, 0);
                    Vector4 w4 = new(1, 0, 0, 0);
                    if (skinJointsForNode != null && joints != null && weights != null)
                    {
                        float w0 = weights[i * 4], w1 = weights[i * 4 + 1], w2 = weights[i * 4 + 2], w3 = weights[i * 4 + 3];
                        float sum = w0 + w1 + w2 + w3;
                        if (sum > 1e-6f)
                        {
                            int j0 = SkinBone(skinJointsForNode, joints[i * 4], boneIndexByNode);
                            int j1 = SkinBone(skinJointsForNode, joints[i * 4 + 1], boneIndexByNode);
                            int j2 = SkinBone(skinJointsForNode, joints[i * 4 + 2], boneIndexByNode);
                            int j3 = SkinBone(skinJointsForNode, joints[i * 4 + 3], boneIndexByNode);
                            float s0 = w0 > 0 ? w0 : 0, s1 = w1 > 0 ? w1 : 0, s2 = w2 > 0 ? w2 : 0, s3 = w3 > 0 ? w3 : 0;
                            // weights are renormalised: some exporters (FBX2glTF) write unnormalised weights
                            if (j0 < 0) s0 = 0; if (j1 < 0) s1 = 0; if (j2 < 0) s2 = 0; if (j3 < 0) s3 = 0;
                            float ns = s0 + s1 + s2 + s3;
                            if (ns > 1e-6f)
                            {
                                j4 = new Vector4(j0 >= 0 ? bones[j0].BindIndex : 0, j1 >= 0 ? bones[j1].BindIndex : 0, j2 >= 0 ? bones[j2].BindIndex : 0, j3 >= 0 ? bones[j3].BindIndex : 0);
                                w4 = new Vector4(s0 / ns, s1 / ns, s2 / ns, s3 / ns);
                            }
                        }
                    }
                    vl.Add(new Vertex(wp, wn, wt, uv, j4, w4));
                    // append per-morph deltas for this vertex (zero for targets absent from this primitive)
                    for (int g = 0; g < morphNames.Count; g++)
                    {
                        int li = globalToPrim[g];
                        if (li >= 0)
                        {
                            var pp = primMorphPos[li];
                            Vector3 dp = world.MultiplyVector(new Vector3(pp[i * 3], pp[i * 3 + 1], pp[i * 3 + 2]));
                            Vector3 dn = Vector3.zero;
                            var nn = primMorphNrm[li];
                            if (nn != null) dn = normalMat.MultiplyVector(new Vector3(nn[i * 3], nn[i * 3 + 1], nn[i * 3 + 2]));
                            matMorphPos[slot][g].Add(dp);
                            matMorphNrm[slot][g].Add(dn);
                        }
                        else
                        {
                            matMorphPos[slot][g].Add(Vector3.zero);
                            matMorphNrm[slot][g].Add(Vector3.zero);
                        }
                    }
                }
                for (int k = 0; k < triCount; k++)
                {
                    int a = indices != null ? indices[k] : k;
                    if (a < 0 || a >= vcount) { il.Add(0); il.Add(0); il.Add(0); continue; }
                    il.Add(baseVertex + (uint)a);
                }
            }
        }
        res.MeshCount = meshNodes;

        // ---------------------------------------------------------------- merge per-material buffers into one mesh
        var mesh = res.Mesh;
        mesh.Name = name;
        var allVerts = new List<Vertex>();
        var allIdx = new List<uint>();
        int totalVerts = 0;
        for (int m = 0; m < matVerts.Count; m++) if (matVerts[m].Count > 0 && matIdx[m].Count > 0) totalVerts += matVerts[m].Count;
        for (int g = 0; g < morphNames.Count; g++)
            mesh.MorphTargets.Add(new MorphTarget { Name = morphNames[g], PositionDeltas = new Vector3[totalVerts], NormalDeltas = new Vector3[totalVerts] });
        for (int m = 0; m < matVerts.Count; m++)
        {
            if (matVerts[m].Count == 0 || matIdx[m].Count == 0) continue;
            uint vbase = (uint)allVerts.Count;
            int istart = allIdx.Count;
            allVerts.AddRange(matVerts[m]);
            foreach (uint ix in matIdx[m]) allIdx.Add(ix + vbase);
            for (int g = 0; g < morphNames.Count && g < matMorphPos[m].Length; g++)
            {
                var pd = matMorphPos[m][g]; var nd = matMorphNrm[m][g];
                var target = mesh.MorphTargets[g];
                int nv = Math.Min(matVerts[m].Count, Math.Min(pd.Count, nd.Count));
                for (int vi = 0; vi < nv; vi++)
                {
                    target.PositionDeltas[vbase + vi] = pd[vi];
                    target.NormalDeltas[vbase + vi] = nd[vi];
                }
            }
            mesh.AddSubMesh(istart, matIdx[m].Count, materials[m].Name, m);
        }
        mesh.Vertices = allVerts.ToArray();
        mesh.Indices = allIdx.ToArray();
        mesh.RecalculateBounds();
        if (settings.Normals == ModelNormalMode.Calculate) mesh.RecalculateNormals();
        if (settings.GenerateTangents || !hadTangent) mesh.RecalculateTangents();
        if (!anyVertex) res.Warnings.Add("glTF contains no triangle geometry with POSITION data.");

        // ---------------------------------------------------------------- animations
        if (j["animations"] is JsonArray anims)
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int ai = 0; ai < anims.Count; ai++)
            {
                if (anims[ai] is not JsonObject ao) continue;
                string rawName = (string)ao["name"];
                if (string.IsNullOrWhiteSpace(rawName)) rawName = "Animation" + (ai + 1);
                string clipName = SanitizeName(rawName, "Animation" + (ai + 1));
                string baseName = clipName; int dup = 2;
                while (!usedNames.Add(clipName)) clipName = baseName + " (" + dup++ + ")";
                var clip = new AnimationClipData { Name = clipName, Loop = true, SampleRate = 30f };
                if (ao["channels"] is JsonArray channels && ao["samplers"] is JsonArray samplers)
                {
                    for (int ci = 0; ci < channels.Count; ci++)
                    {
                        if (channels[ci] is not JsonObject co) continue;
                        if (co["target"] is not JsonObject to) continue;
                        string path = (string)to["path"] ?? "";
                        if (path == "weights")
                        {
                            int wn = to["node"] != null ? (int)to["node"] : -1;
                            if (wn < 0 || wn >= nodes.Count || nodes[wn].Mesh < 0 || meshDefs == null || nodes[wn].Mesh >= meshDefs.Count || meshDefs[nodes[wn].Mesh] is not JsonObject wmesh)
                            { res.SkippedChannels++; continue; }
                            string[] wtNames = null; int targetCount = 0;
                            if (wmesh["extras"] is JsonObject wex && wex["targetNames"] is JsonArray wtna)
                            {
                                targetCount = wtna.Count; wtNames = new string[targetCount];
                                for (int k = 0; k < targetCount; k++) wtNames[k] = (string)wtna[k] ?? "";
                            }
                            if (targetCount == 0 && wmesh["primitives"] is JsonArray wpr && wpr.Count > 0 && wpr[0] is JsonObject wp0 && wp0["targets"] is JsonArray wt0)
                                targetCount = wt0.Count;
                            int wsi = co["sampler"] != null ? (int)co["sampler"] : -1;
                            if (wsi < 0 || wsi >= samplers.Count || samplers[wsi] is not JsonObject wso || targetCount <= 0) { res.SkippedChannels++; continue; }
                            int win = wso["input"] != null ? (int)wso["input"] : -1;
                            int wout = wso["output"] != null ? (int)wso["output"] : -1;
                            if (win < 0 || wout < 0) { res.SkippedChannels++; continue; }
                            float[] wtimes = doc.ReadFloats(win); float[] wvals = doc.ReadFloats(wout);
                            if (wtimes.Length == 0 || wvals.Length < wtimes.Length * targetCount) { res.SkippedChannels++; continue; }
                            for (int k = 0; k < targetCount; k++)
                            {
                                string wTargetName = wtNames != null && k < wtNames.Length && !string.IsNullOrWhiteSpace(wtNames[k]) ? wtNames[k] : "Morph_" + k;
                                var mt = clip.MorphTracks.Find(m => m.Target == wTargetName);
                                if (mt == null) { mt = new MorphTrack { Target = wTargetName }; clip.MorphTracks.Add(mt); }
                                for (int f = 0; f < wtimes.Length; f++) { mt.Times.Add(wtimes[f]); mt.Values.Add(wvals[f * targetCount + k]); }
                            }
                            continue;
                        }
                        SkeletonTrackTarget target;
                        if (path == "translation") target = SkeletonTrackTarget.Translation;
                        else if (path == "rotation") target = SkeletonTrackTarget.Rotation;
                        else if (path == "scale") target = SkeletonTrackTarget.Scale;
                        else { res.SkippedChannels++; continue; }
                        int tn = to["node"] != null ? (int)to["node"] : -1;
                        if (tn < 0 || tn >= nodes.Count || boneIndexByNode[tn] < 0) { res.SkippedChannels++; continue; }
                        int si = co["sampler"] != null ? (int)co["sampler"] : -1;
                        if (si < 0 || si >= samplers.Count || samplers[si] is not JsonObject so) continue;
                        int inputAcc = so["input"] != null ? (int)so["input"] : -1;
                        int outputAcc = so["output"] != null ? (int)so["output"] : -1;
                        if (inputAcc < 0 || outputAcc < 0) continue;
                        float[] times = doc.ReadFloats(inputAcc);
                        float[] output = doc.ReadFloats(outputAcc);
                        int n = times.Length;
                        if (n == 0) continue;
                        int comps = target == SkeletonTrackTarget.Rotation ? 4 : 3;
                        string interp = (string)so["interpolation"] ?? "LINEAR";
                        var track = new SkeletonTrack { Path = bonePaths[boneIndexByNode[tn]], Target = target };
                        bool ok = true;
                        if (interp == "CUBICSPLINE")
                        {
                            if (output.Length < n * comps * 3) { ok = false; }
                            else
                            {
                                track.Interpolation = SkeletonInterpolation.CubicSpline;
                                track.InTangents = new List<Vector4>(n);
                                track.OutTangents = new List<Vector4>(n);
                                for (int k = 0; k < n; k++)
                                {
                                    int stride = comps * 3;
                                    track.Times.Add(times[k]);
                                    track.InTangents.Add(new Vector4(output[k * stride], output[k * stride + 1], output[k * stride + 2], comps == 4 ? output[k * stride + 3] : 0));
                                    track.Values.Add(ReadValue(output, k * stride + comps, comps, target));
                                    track.OutTangents.Add(new Vector4(output[k * stride + comps * 2], output[k * stride + comps * 2 + 1], output[k * stride + comps * 2 + 2], comps == 4 ? output[k * stride + comps * 2 + 3] : 0));
                                }
                            }
                        }
                        else
                        {
                            if (output.Length < n * comps) { ok = false; }
                            else
                            {
                                track.Interpolation = interp == "STEP" ? SkeletonInterpolation.Step : SkeletonInterpolation.Linear;
                                for (int k = 0; k < n; k++)
                                {
                                    track.Times.Add(times[k]);
                                    track.Values.Add(ReadValue(output, k * comps, comps, target));
                                }
                            }
                        }
                        if (!ok) { res.Warnings.Add($"Skipped malformed animation channel '{path}' in '{clipName}'."); continue; }
                        clip.SkeletonTracks.Add(track);
                    }
                }
                if (clip.SkeletonTracks.Count == 0 && clip.MorphTracks.Count == 0) continue;
                // average key rate for display
                float dur = clip.Length;
                int maxKeys = 0; foreach (var t in clip.SkeletonTracks) if (t.KeyCount > maxKeys) maxKeys = t.KeyCount;
                foreach (var mt in clip.MorphTracks) if (mt.Times.Count > maxKeys) maxKeys = mt.Times.Count;
                clip.SampleRate = dur > 1e-4f && maxKeys > 1 ? MathF.Round((maxKeys - 1) / dur) : 30f;
                if (clip.SampleRate < 1f || clip.SampleRate > 240f) clip.SampleRate = 30f;
                res.Clips.Add(clip);
            }
        }
        if (res.SkippedChannels > 0) res.Warnings.Add($"{res.SkippedChannels} animation channel(s) target unknown nodes or malformed data and were skipped.");
        return res;
    }

    static Vector4 ReadValue(float[] output, int offset, int comps, SkeletonTrackTarget target)
    {
        if (target == SkeletonTrackTarget.Rotation)
        {
            var q = new Quaternion(output[offset], output[offset + 1], output[offset + 2], output[offset + 3]).normalized;
            return new Vector4(q.x, q.y, q.z, q.w);
        }
        return new Vector4(output[offset], output[offset + 1], output[offset + 2], 0f);
    }

    static int SkinBone(int[] skinJoints, int localJoint, int[] boneIndexByNode)
    {
        if (localJoint < 0 || localJoint >= skinJoints.Length) return -1;
        int node = skinJoints[localJoint];
        return node >= 0 && node < boneIndexByNode.Length ? boneIndexByNode[node] : -1;
    }

    static float LinearToSrgb(float linear) => linear <= 0f ? 0f : MathF.Pow(linear, 1f / 2.2f);

    static void DecomposeMatrix(Matrix4x4 m, out Vector3 t, out Quaternion r, out Vector3 s)
    {
        t = new Vector3(m.m12, m.m13, m.m14);
        Vector3 c0 = new(m.m0, m.m1, m.m2), c1 = new(m.m4, m.m5, m.m6), c2 = new(m.m8, m.m9, m.m10);
        s = new Vector3(c0.magnitude, c1.magnitude, c2.magnitude);
        if (s.x < 1e-12f) s.x = 1f; if (s.y < 1e-12f) s.y = 1f; if (s.z < 1e-12f) s.z = 1f;
        float det = m.m0 * (m.m5 * m.m10 - m.m9 * m.m6) - m.m4 * (m.m1 * m.m10 - m.m9 * m.m2) + m.m8 * (m.m1 * m.m6 - m.m5 * m.m2);
        if (det < 0f) s.x = -s.x;
        r = Quaternion.FromRotationMatrix(c0 / s.x, c1 / s.y, c2 / s.z).normalized;
    }

    internal static string SanitizeName(string raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw.Trim())
        {
            if (ch == '/' || ch == '\\' || ch == ':' || ch == '*' || ch == '?' || ch == '"' || ch == '<' || ch == '>' || ch == '|' || ch < 32) sb.Append('_');
            else sb.Append(ch);
        }
        string s = sb.ToString().Trim();
        return s.Length == 0 ? fallback : s;
    }

    // ================================================================== document reader
    sealed class GNode
    {
        public int Index; public string Name = ""; public int[] Children = Array.Empty<int>();
        public int Mesh = -1, Skin = -1, Parent = -1;
        public Vector3 T = Vector3.zero; public Quaternion R = Quaternion.identity; public Vector3 S = Vector3.one;
    }

    sealed class GltfDoc
    {
        public JsonObject J;
        public byte[] Bin;
        public string BaseDir = "";
        readonly Dictionary<int, byte[]> _buffers = new();

        public static GltfDoc Load(string filePath)
        {
            byte[] file = File.ReadAllBytes(filePath);
            string json = null; byte[] bin = null;
            if (file.Length >= 12 && file[0] == 'g' && file[1] == 'l' && file[2] == 'T' && file[3] == 'F')
            {
                int off = 12;
                while (off + 8 <= file.Length)
                {
                    int clen = BitConverter.ToInt32(file, off), ctype = BitConverter.ToInt32(file, off + 4);
                    off += 8;
                    if (clen < 0 || off + clen > file.Length) break;
                    if (ctype == 0x4E4F534A) json = Encoding.UTF8.GetString(file, off, clen);
                    else if (ctype == 0x004E4942) { bin = new byte[clen]; Array.Copy(file, off, bin, 0, clen); }
                    off += clen;
                }
            }
            else json = Encoding.UTF8.GetString(file);
            JsonObject jo = null;
            try { jo = JsonNode.Parse(json ?? "{}") as JsonObject; } catch (Exception ex) { throw new InvalidDataException("Invalid glTF JSON: " + ex.Message); }
            if (jo == null) throw new InvalidDataException("glTF JSON root is not an object.");
            string ver = jo["asset"]?["version"]?.ToString() ?? "";
            if (!ver.StartsWith("2", StringComparison.Ordinal)) throw new InvalidDataException($"Unsupported glTF version '{ver}' (only 2.x is supported).");
            return new GltfDoc { J = jo, Bin = bin, BaseDir = Path.GetDirectoryName(Path.GetFullPath(filePath)) ?? "" };
        }

        byte[] Buffer(int index)
        {
            if (index < 0) return Array.Empty<byte>();
            if (_buffers.TryGetValue(index, out var b)) return b;
            byte[] data = Array.Empty<byte>();
            if (J["buffers"] is JsonArray bufs && index < bufs.Count && bufs[index] is JsonObject bo)
            {
                string uri = (string)bo["uri"];
                if (string.IsNullOrEmpty(uri))
                {
                    if (index == 0 && Bin != null) data = Bin;
                }
                else if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = uri.IndexOf(',');
                    if (comma > 0) data = Convert.FromBase64String(uri.Substring(comma + 1));
                }
                else
                {
                    string rel = Uri.UnescapeDataString(uri);
                    string full = Path.GetFullPath(Path.Combine(BaseDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (File.Exists(full)) data = File.ReadAllBytes(full);
                    else Debug.LogWarning("glTF external buffer not found: " + uri);
                }
            }
            _buffers[index] = data;
            return data;
        }

        struct Acc
        {
            public byte[] Buf; public int Offset, Count, Comps, CompSize, CompType, Stride; public bool Normalized, Valid;
        }

        static int CompsOf(string type) => type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16, _ => 0 };

        static int SizeOf(int componentType) => componentType switch { 5120 => 1, 5121 => 1, 5122 => 2, 5123 => 2, 5125 => 4, 5126 => 4, _ => 0 };

        Acc Info(int ai)
        {
            var a = new Acc();
            if (J["accessors"] is not JsonArray accs || ai < 0 || ai >= accs.Count || accs[ai] is not JsonObject ao) return a;
            a.Count = ao["count"] != null ? (int)ao["count"] : 0;
            a.Comps = CompsOf((string)ao["type"] ?? "");
            a.CompType = ao["componentType"] != null ? (int)ao["componentType"] : 0;
            a.Normalized = ao["normalized"] != null && (bool)ao["normalized"];
            a.CompSize = SizeOf(a.CompType);
            if (a.Count <= 0 || a.Comps <= 0 || a.CompSize <= 0 || ao["bufferView"] == null) return a;
            int bvIndex = (int)ao["bufferView"];
            if (J["bufferViews"] is not JsonArray bvs || bvIndex < 0 || bvIndex >= bvs.Count || bvs[bvIndex] is not JsonObject bvo) return a;
            int bufIndex = bvo["buffer"] != null ? (int)bvo["buffer"] : 0;
            byte[] buf = Buffer(bufIndex);
            int bvOff = bvo["byteOffset"] != null ? (int)bvo["byteOffset"] : 0;
            int accOff = ao["byteOffset"] != null ? (int)ao["byteOffset"] : 0;
            int elem = a.Comps * a.CompSize;
            int stride = bvo["byteStride"] != null ? (int)bvo["byteStride"] : elem;
            if (stride < elem) stride = elem;
            int off = bvOff + accOff;
            if (buf.Length == 0 || off < 0 || off >= buf.Length) return a;
            int maxCount = (buf.Length - off - elem) / stride + 1;
            if (a.Count > maxCount) a.Count = Math.Max(0, maxCount);
            a.Buf = buf; a.Offset = off; a.Stride = stride; a.Valid = a.Count > 0;
            return a;
        }

        static float ReadComp(byte[] b, int off, int ct, bool norm)
        {
            switch (ct)
            {
                case 5120: { sbyte v = (sbyte)b[off]; return norm ? MathF.Max(v / 127f, -1f) : v; }
                case 5121: { byte v = b[off]; return norm ? v / 255f : v; }
                case 5122: { short v = BitConverter.ToInt16(b, off); return norm ? MathF.Max(v / 32767f, -1f) : v; }
                case 5123: { ushort v = BitConverter.ToUInt16(b, off); return norm ? v / 65535f : v; }
                case 5125: return BitConverter.ToUInt32(b, off);
                case 5126: return BitConverter.ToSingle(b, off);
                default: return 0f;
            }
        }

        public float[] ReadFloats(int ai)
        {
            var a = Info(ai);
            if (!a.Valid) return Array.Empty<float>();
            var res = new float[a.Count * a.Comps];
            int k = 0;
            for (int i = 0; i < a.Count; i++)
            {
                int baseOff = a.Offset + i * a.Stride;
                for (int c = 0; c < a.Comps; c++) res[k++] = ReadComp(a.Buf, baseOff + c * a.CompSize, a.CompType, a.Normalized);
            }
            return res;
        }

        /// <summary>Name of a glTF image (empty when unnamed / out of range).</summary>
        public string ImageName(int imageIndex)
        {
            if (J["images"] is JsonArray imgs && imageIndex >= 0 && imageIndex < imgs.Count && imgs[imageIndex] is JsonObject io)
                return (string)io["name"] ?? "";
            return "";
        }

        /// <summary>Full path of an external (non-data URI) glTF image file; false for embedded bufferView / data URI images.</summary>
        public bool TryGetImageFile(int imageIndex, out string fullPath)
        {
            fullPath = null;
            if (J["images"] is not JsonArray imgs || imageIndex < 0 || imageIndex >= imgs.Count || imgs[imageIndex] is not JsonObject io) return false;
            if (io["uri"] is not JsonValue uv || !uv.TryGetValue<string>(out var uri) || string.IsNullOrEmpty(uri)) return false;
            if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return false;
            string rel = Uri.UnescapeDataString(uri);
            string full = Path.GetFullPath(Path.Combine(BaseDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(full)) return false;
            fullPath = full;
            return true;
        }

        /// <summary>Raw encoded bytes of a glTF image: bufferView (embedded), data: URI or external file next to the model.</summary>
        public byte[] ReadImage(int imageIndex, out string mime, out string uriName)
        {
            mime = ""; uriName = "";
            if (J["images"] is not JsonArray imgs || imageIndex < 0 || imageIndex >= imgs.Count || imgs[imageIndex] is not JsonObject io) return null;
            if (io["uri"] is JsonValue uv && uv.TryGetValue<string>(out var uri) && !string.IsNullOrEmpty(uri))
            {
                if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = uri.IndexOf(',');
                    if (comma <= 0) return null;
                    string meta = uri.Substring(0, comma);
                    int semi = meta.IndexOf(';');
                    mime = semi > 5 ? meta.Substring(5, semi - 5) : "";
                    try { return Convert.FromBase64String(uri.Substring(comma + 1)); } catch { return null; }
                }
                string rel = Uri.UnescapeDataString(uri);
                uriName = Path.GetFileNameWithoutExtension(rel);
                string full = Path.GetFullPath(Path.Combine(BaseDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (File.Exists(full))
                {
                    mime = Path.GetExtension(full).TrimStart('.').ToLowerInvariant();
                    return File.ReadAllBytes(full);
                }
                Debug.LogWarning("glTF external image not found: " + uri);
                return null;
            }
            if (io["bufferView"] != null)
            {
                mime = (string)io["mimeType"] ?? "";
                int bvIndex = (int)io["bufferView"];
                if (J["bufferViews"] is JsonArray bvs && bvIndex >= 0 && bvIndex < bvs.Count && bvs[bvIndex] is JsonObject bvo)
                {
                    int bufIndex = bvo["buffer"] != null ? (int)bvo["buffer"] : 0;
                    byte[] buf = Buffer(bufIndex);
                    int off = bvo["byteOffset"] != null ? (int)bvo["byteOffset"] : 0;
                    int len = bvo["byteLength"] != null ? (int)bvo["byteLength"] : 0;
                    if (buf.Length > 0 && off >= 0 && len > 0 && off + len <= buf.Length)
                    {
                        var data = new byte[len];
                        Array.Copy(buf, off, data, 0, len);
                        return data;
                    }
                }
            }
            return null;
        }

        public int[] ReadInts(int ai)
        {
            var a = Info(ai);
            if (!a.Valid) return Array.Empty<int>();
            var res = new int[a.Count * a.Comps];
            int k = 0;
            for (int i = 0; i < a.Count; i++)
            {
                int baseOff = a.Offset + i * a.Stride;
                for (int c = 0; c < a.Comps; c++) res[k++] = ReadIntComp(a.Buf, baseOff + c * a.CompSize, a.CompType);
            }
            return res;
        }

        static int ReadIntComp(byte[] b, int off, int ct)
        {
            switch (ct)
            {
                case 5120: return (sbyte)b[off];
                case 5121: return b[off];
                case 5122: return BitConverter.ToInt16(b, off);
                case 5123: return BitConverter.ToUInt16(b, off);
                case 5125: return (int)BitConverter.ToUInt32(b, off);
                case 5126: return (int)BitConverter.ToSingle(b, off);
                default: return 0;
            }
        }
    }
}
