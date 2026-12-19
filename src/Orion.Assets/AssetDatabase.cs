using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orion.Assets;

public enum AssetKind { Unknown, Folder, Texture, Model, Material, Animation, Scene, Shader, Controller, Text, RenderPipeline }

public sealed class AssetEntry
{
    public string Guid = "";
    public string RelativePath = "";   // "Assets/Models/cube.obj"
    public string FullPath = "";
    public string FileName = "";
    public string Name = "";           // without extension
    public string Extension = "";      // ".obj" (lowercase, empty for folders)
    public AssetKind Kind;
    public bool IsFolder;
    public string ThumbnailPath => IsFolder ? null : AssetDatabase.ThumbnailPath(Guid);

    public string KindLabel => Kind switch
    {
        AssetKind.Folder => "Folder", AssetKind.Texture => "Texture2D", AssetKind.Model => "Mesh", AssetKind.Material => "Material",
        AssetKind.Animation => "AnimationClip", AssetKind.Scene => "SceneAsset", AssetKind.Shader => "Shader", AssetKind.Controller => "AnimatorController", AssetKind.Text => "TextAsset", AssetKind.RenderPipeline => "RenderPipelineAsset", _ => "DefaultAsset"
    };
}

/// <summary>Unity-style AssetDatabase: GUID .meta files, change detection, import pipeline, artifacts and thumbnails.</summary>
public static class AssetDatabase
{
    public static string Root { get; private set; } = "";
    public static string AssetsPath => Path.Combine(Root, "Assets");
    public static string LibraryPath => Path.Combine(Root, "Library");
    public static string ThumbnailDir => Path.Combine(LibraryPath, "Thumbnails");
    public static string ArtifactDir => Path.Combine(LibraryPath, "Artifacts");
    public static bool IsInitialized => !string.IsNullOrEmpty(Root);

    static readonly List<AssetEntry> s_Entries = new();
    static readonly Dictionary<string, AssetEntry> s_ByGuid = new();
    static readonly Dictionary<string, AssetEntry> s_ByPath = new();
    static readonly Dictionary<string, (long mtime, long size, string hash)> s_ImportCache = new();

    // ---- build target / graphics backend (texture compression depends on it, like Unity's per-platform texture settings)
    public static string GraphicsBackendName { get; private set; } = "Unknown";
    public static bool BcCompressionSupported { get; private set; } = false;
    /// <summary>7: glTF PBR texture import (extracted PNG texture assets + packed ORM maps + emissive maps).
    /// 8: external glTF normal-map PNGs get the Normal Map import type (BC5) when their .meta has no explicit settings.</summary>
    public const int ImporterVersion = 8;
    static bool _pendingRescan;
    /// <summary>Backend profile shown in asset inspectors, e.g. "Vulkan · BC compression".</summary>
    public static string BackendProfile => BcCompressionSupported ? $"{GraphicsBackendName} · BC compression" : $"{GraphicsBackendName} · uncompressed";
    public static string BackendKey => (GraphicsBackendName + (BcCompressionSupported ? "+bc" : "+raw")).ToLowerInvariant();
    /// <summary>Selects the texture compression profile for the active graphics backend (BC for Vulkan / DX11 / DX12 / Metal).</summary>
    public static void SetGraphicsBackend(string backendName, bool bcSupported)
    {
        string name = string.IsNullOrEmpty(backendName) ? "Unknown" : backendName;
        bool bc = bcSupported && name is "Vulkan" or "D3D12" or "D3D11" or "Metal";
        GraphicsBackendName = name; BcCompressionSupported = bc;
    }
    static readonly Dictionary<string, object> s_LoadCache = new();
    static readonly object s_Lock = new();

    public static event Action Refreshed;
    public static event Action<AssetEntry> Imported;

    /// <summary>Optional GPU-backed thumbnail provider for 3D assets (returns 64x64 RGBA).</summary>
    public static Func<AssetEntry, byte[]> RgbaThumbnailGenerator;

    public const int ThumbnailSize = 64;

    public static IReadOnlyList<AssetEntry> Entries { get { lock (s_Lock) return s_Entries.ToArray(); } }

    public static void Initialize(string projectRoot)
    {
        Root = Path.GetFullPath(projectRoot);
        Directory.CreateDirectory(AssetsPath);
        Directory.CreateDirectory(LibraryPath);
        Directory.CreateDirectory(ThumbnailDir);
        Directory.CreateDirectory(ArtifactDir);
        LoadImportCache();
        Refresh();
    }

    public static void Shutdown() { Root = ""; s_Entries.Clear(); s_ByGuid.Clear(); s_ByPath.Clear(); s_ImportCache.Clear(); s_LoadCache.Clear(); }

    // ------------------------------------------------------------------ helpers
    public static string FullFromRel(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
    public static string RelFromFull(string full)
    {
        string r = Path.GetRelativePath(Root, full).Replace('\\', '/');
        return r;
    }
    public static string ThumbnailPath(string guid) => Path.Combine(ThumbnailDir, guid + ".png");
    public static string ArtifactPath(string guid, string ext) => Path.Combine(ArtifactDir, guid + ext);
    static string MetaPath(string fullPath) => fullPath + ".meta";

    static string NewGuid() => Guid.NewGuid().ToString("N");

    static JsonObject ReadMeta(string fullPath)
    {
        string meta = MetaPath(fullPath);
        if (!File.Exists(meta)) return null;
        try { return JsonNode.Parse(File.ReadAllText(meta)) as JsonObject; }
        catch { return null; }
    }

    static void WriteMeta(string fullPath, JsonObject o) => File.WriteAllText(MetaPath(fullPath), o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    static string ReadMetaGuid(string fullPath)
    {
        var o = ReadMeta(fullPath);
        return (string)o?["guid"];
    }

    static string EnsureMeta(string fullPath)
    {
        string guid = ReadMetaGuid(fullPath);
        if (!string.IsNullOrEmpty(guid)) return guid;
        guid = NewGuid();
        var o = new JsonObject { ["guid"] = guid, ["importer"] = Path.GetExtension(fullPath).ToLowerInvariant() + "Importer", ["importerVersion"] = ImporterVersion };
        WriteMeta(fullPath, o);
        return guid;
    }

    // ------------------------------------------------------------------ importer settings (stored in the .meta file, like Unity)
    static JsonObject ReadSettingsJson(string fullPath) => ReadMeta(fullPath)?["settings"] as JsonObject;

    static void WriteSettingsJson(AssetEntry e, JsonObject settings)
    {
        var meta = ReadMeta(e.FullPath) ?? new JsonObject { ["guid"] = e.Guid, ["importer"] = e.Extension + "Importer" };
        meta["guid"] = e.Guid;
        meta["importerVersion"] = ImporterVersion;
        meta["settings"] = settings;
        WriteMeta(e.FullPath, meta);
    }

    public static TextureImportSettings GetTextureSettings(string guid) => TextureImportSettings.FromJson(ReadSettingsJson(GetEntry(guid)?.FullPath ?? ""));
    public static ModelImportSettings GetModelSettings(string guid) => ModelImportSettings.FromJson(ReadSettingsJson(GetEntry(guid)?.FullPath ?? ""));
    public static AnimationImportSettings GetAnimationSettings(string guid)
    {
        var e = GetEntry(guid);
        var s = AnimationImportSettings.FromJson(ReadSettingsJson(e?.FullPath ?? ""));
        if (ReadSettingsJson(e?.FullPath ?? "") == null)
        {
            var clip = LoadClip(guid);
            if (clip != null) { s.Loop = clip.Loop; s.SampleRate = clip.SampleRate; }
        }
        return s;
    }
    public static void SetTextureSettings(string guid, TextureImportSettings settings)
    {
        var e = GetEntry(guid); if (e == null) return;
        WriteSettingsJson(e, settings.ToJson());
        Reimport(guid);
    }
    public static void SetModelSettings(string guid, ModelImportSettings settings)
    {
        var e = GetEntry(guid); if (e == null) return;
        WriteSettingsJson(e, settings.ToJson());
        Reimport(guid);
    }
    public static void SetAnimationSettings(string guid, AnimationImportSettings settings, bool applyToClip = true)
    {
        var e = GetEntry(guid); if (e == null) return;
        WriteSettingsJson(e, settings.ToJson());
        if (applyToClip) Reimport(guid);
    }

    /// <summary>Signature of everything that influences an asset's import result (source mtime/size are checked separately).</summary>
    static string ImportHash(AssetEntry e) => e.Kind switch
    {
        AssetKind.Texture => $"t|{ImporterVersion}|p2|{BackendKey}|{TextureImportSettings.FromJson(ReadSettingsJson(e.FullPath)).Hash()}",
        AssetKind.Model => $"m|{ImporterVersion}|{ModelImportSettings.FromJson(ReadSettingsJson(e.FullPath)).Hash()}",
        AssetKind.Animation => $"a|{ImporterVersion}|{AnimationImportSettings.FromJson(ReadSettingsJson(e.FullPath)).Hash()}",
        _ => "raw",
    };

    /// <summary>Re-imports an asset (after import settings changed or its source was replaced): drops caches, rebuilds artifacts and thumbnails, notifies listeners.</summary>
    public static void Reimport(string guid)
    {
        var e = GetEntry(guid);
        if (e == null || e.IsFolder) return;
        lock (s_Lock)
        {
            foreach (var prefix in new[] { "tex:", "mesh:", "model:", "mat:", "clip:", "texart:", "texinfo:", "graph:", "ctrl:" }) s_LoadCache.Remove(prefix + guid);
        }
        try
        {
            if (e.Kind == AssetKind.Texture) { try { File.Delete(ArtifactPath(guid, ".tex")); } catch { } }
            if (e.Kind == AssetKind.Model)
            {
                try { File.Delete(ArtifactPath(guid, ".mesh")); } catch { }
                try { File.Delete(ArtifactPath(guid, ".model")); } catch { }
            }
            if (e.Kind == AssetKind.Model || e.Kind == AssetKind.Material) { try { File.Delete(ThumbnailPath(guid)); } catch { } }
            Import(e);
            var fi = new FileInfo(e.FullPath);
            s_ImportCache[e.RelativePath] = (fi.LastWriteTimeUtc.Ticks, fi.Length, ImportHash(e));
            SaveImportCache();
            Imported?.Invoke(e);
            if (_pendingRescan) Refresh();
        }
        catch (Exception ex) { Debug.LogError($"Reimport failed for {e.RelativePath}: {ex.Message}"); }
    }

    public static AssetKind KindOfExtension(string ext)
    {
        switch (ext.ToLowerInvariant())
        {
            case ".png": case ".jpg": case ".jpeg": case ".tga": case ".bmp": case ".hdr": case ".cube": return AssetKind.Texture;
            case ".obj": case ".glb": case ".gltf": return AssetKind.Model;
            case ".mat": return AssetKind.Material;
            case ".anim": return AssetKind.Animation;
            case ".scene": return AssetKind.Scene;
            case ".wgsl": case ".shader": case ".shadergraph": return AssetKind.Shader;
            case ".controller": return AssetKind.Controller;
            case ".renderpipeline": return AssetKind.RenderPipeline;
            case ".txt": case ".json": case ".md": return AssetKind.Text;
            default: return AssetKind.Unknown;
        }
    }

    // ------------------------------------------------------------------ scanning / import
    public static void Refresh()
    {
        // Importers can create derived assets (e.g. glTF skeletal clips as .anim files): rescan until no new files appear.
        for (int pass = 0; pass < 3; pass++)
        {
            _pendingRescan = false;
            lock (s_Lock)
            {
                s_Entries.Clear(); s_ByGuid.Clear(); s_ByPath.Clear(); s_LoadCache.Clear();
                if (!Directory.Exists(AssetsPath)) Directory.CreateDirectory(AssetsPath);
                ScanDirectory(AssetsPath, "Assets");
                SaveImportCache();
            }
            if (!_pendingRescan) break;
        }
        _pendingRescan = false;
        Refreshed?.Invoke();
    }

    static void ScanDirectory(string fullDir, string relDir)
    {
        EnsureMeta(fullDir);
        AddEntry(fullDir, relDir, true);
        foreach (var d in Directory.GetDirectories(fullDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(d);
            if (name.StartsWith(".")) continue;
            ScanDirectory(d, relDir + "/" + name);
        }
        foreach (var f in Directory.GetFiles(fullDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).StartsWith(".")) continue;
            string rel = relDir + "/" + Path.GetFileName(f);
            AddEntry(f, rel, false);
        }
    }

    static void AddEntry(string fullPath, string relPath, bool isFolder)
    {
        string guid = EnsureMeta(fullPath);
        var info = new FileInfo(fullPath);
        string ext = isFolder ? "" : info.Extension.ToLowerInvariant();
        var entry = new AssetEntry
        {
            Guid = guid, RelativePath = relPath, FullPath = fullPath, FileName = Path.GetFileName(fullPath),
            Name = isFolder ? Path.GetFileName(fullPath) : Path.GetFileNameWithoutExtension(fullPath),
            Extension = ext, IsFolder = isFolder, Kind = isFolder ? AssetKind.Folder : KindOfExtension(ext)
        };
        s_Entries.Add(entry); s_ByGuid[guid] = entry; s_ByPath[relPath] = entry;
        if (!isFolder)
        {
            s_ImportCache.TryGetValue(relPath, out var cached);
            string hash = ImportHash(entry);
            bool changed = cached.mtime != info.LastWriteTimeUtc.Ticks || cached.size != info.Length || cached.hash != hash;
            if (changed || !IsArtifactValid(entry))
            {
                try
                {
                    Import(entry);
                    // re-stat: some importers (animation resample) rewrite the asset file — cache the post-import state so the next refresh is a no-op
                    var fi = new FileInfo(entry.FullPath);
                    s_ImportCache[relPath] = (fi.LastWriteTimeUtc.Ticks, fi.Length, hash);
                    Imported?.Invoke(entry);
                }
                catch (Exception ex) { Debug.LogError($"Failed to import {relPath}: {ex.Message}"); }
            }
        }
    }

    static bool IsArtifactValid(AssetEntry e)
    {
        switch (e.Kind)
        {
            case AssetKind.Model: return GltfImporter.IsGltfExtension(e.Extension) ? File.Exists(ArtifactPath(e.Guid, ".model")) : File.Exists(ArtifactPath(e.Guid, ".mesh"));
            case AssetKind.Texture: return e.Extension != ".png" || File.Exists(ArtifactPath(e.Guid, ".tex"));
            case AssetKind.Material: return File.Exists(ThumbnailPath(e.Guid));
            default: return true;
        }
    }

    static void Import(AssetEntry e)
    {
        switch (e.Kind)
        {
            case AssetKind.Texture: ImportTexture(e); break;
            case AssetKind.Model: ImportModel(e); break;
            case AssetKind.Material: EnsureMaterialThumbnail(e); break;
            case AssetKind.Animation: ImportAnimation(e); break;
            case AssetKind.Scene: JsonNode.Parse(File.ReadAllText(e.FullPath)); break;
            case AssetKind.RenderPipeline: JsonNode.Parse(File.ReadAllText(e.FullPath)); break;
        }
    }

    /// <summary>Imports a PNG according to its TextureImportSettings: downsample, mip chain, backend-aware BC compression, artifact + thumbnail.</summary>
    static void ImportTexture(AssetEntry e)
    {
        if (e.Extension != ".png" && e.Extension != ".jpg" && e.Extension != ".jpeg") return;
        var settings = TextureImportSettings.FromJson(ReadSettingsJson(e.FullPath));
        var t = e.Extension == ".png" ? PngCodec.Decode(File.ReadAllBytes(e.FullPath)) : JpegCodec.Decode(File.ReadAllBytes(e.FullPath));
        var src = new Texture2DData(e.Name, t.width, t.height, t.rgba ?? new byte[Math.Max(1, t.width * t.height * 4)]);
        var artifact = TextureImporter.Build(src, settings, BcCompressionSupported);
        Directory.CreateDirectory(ArtifactDir);
        artifact.Save(ArtifactPath(e.Guid, ".tex"));
        // thumbnail/preview is decoded from the imported artifact (mip 0) so it reflects compression, max size and texture type
        // (e.g. a Normal Map texture compressed to BC5 previews with its reconstructed Z channel, BC4 masks as greyscale, ...)
        byte[] previewRgba = BcDecoder.Decode(artifact.Format, artifact.Mips[0], artifact.Width, artifact.Height);
        var preview = new Texture2DData(e.Name, artifact.Width, artifact.Height, previewRgba);
        File.WriteAllBytes(ThumbnailPath(e.Guid), PngCodec.Encode(ThumbnailSize, ThumbnailSize, preview.FitSquare(ThumbnailSize).Rgba));
    }

    /// <summary>Animation clip import: applies loop setting and optional curve resampling (bakes linear keys at the sample rate).</summary>
    static void ImportAnimation(AssetEntry e)
    {
        var clip = AnimationClipData.FromJson(JsonNode.Parse(File.ReadAllText(e.FullPath)) as JsonObject);
        var s = AnimationImportSettings.FromJson(ReadSettingsJson(e.FullPath));
        bool dirty = false;
        if (clip.Loop != s.Loop) { clip.Loop = s.Loop; dirty = true; }
        if (s.ResampleCurves)
        {
            ResampleClip(clip, s.SampleRate);
            dirty = true;
        }
        else if (MathF.Abs(clip.SampleRate - s.SampleRate) > 1e-3f && s.ResampleCurves == false && ReadSettingsJson(e.FullPath) != null)
        {
            // keep the authored sample rate unless the user asks for resampling
        }
        if (dirty)
        {
            clip.Name = e.Name;
            File.WriteAllText(e.FullPath, clip.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    /// <summary>Bakes every binding curve into linear keys sampled at <paramref name="rate"/> fps over the clip length.</summary>
    public static void ResampleClip(AnimationClipData clip, float rate)
    {
        rate = Mathf.Clamp(rate, 1f, 240f);
        float len = MathF.Max(0.01f, clip.Length);
        int steps = Math.Max(1, (int)MathF.Round(len * rate));
        foreach (var b in clip.Bindings)
        {
            var srcCurve = b.Curve.Clone();
            b.Curve.Keys.Clear();
            for (int i = 0; i <= steps; i++)
            {
                float t = MathF.Min(len, i / rate);
                b.Curve.Keys.Add(new Keyframe(t, srcCurve.Evaluate(t), 0f, 0f, KeyInterpolation.Linear));
            }
        }
        clip.SampleRate = rate;
    }

    static byte[] FitSquareRaw(int w, int h, byte[] rgba, int size)
    {
        var data = new Texture2DData(e_placeholderName, w, h, rgba);
        return data.FitSquare(size).Rgba;
    }
    const string e_placeholderName = "Texture";

    static void ImportModel(AssetEntry e)
    {
        var settings = ModelImportSettings.FromJson(ReadSettingsJson(e.FullPath));
        if (GltfImporter.IsGltfExtension(e.Extension))
        {
            var res = GltfImporter.Import(e.FullPath, e.Name, settings);
            foreach (var w in res.Warnings) Debug.LogWarning($"[glTF] {e.RelativePath}: {w}");
            var model = new ModelAsset
            {
                Name = e.Name, SourcePath = e.RelativePath, Mesh = res.Mesh, PaletteCount = res.PaletteCount,
                AnimationCount = res.Clips.Count, SourceNodeCount = res.NodeCount, SourceMeshCount = res.MeshCount, SkippedChannels = res.SkippedChannels,
            };
            model.Bones.AddRange(res.Bones);
            model.Materials.AddRange(res.Materials);
            foreach (var c in res.Clips) model.ClipNames.Add(c.Name);
            // textures referenced by the embedded materials are extracted next to the model; replace "$gltf:key" placeholders with GUIDs
            var texGuids = SyncGeneratedTextures(e, res.Textures);
            foreach (var md in model.Materials) ResolveModelTextureRefs(md, texGuids);
            SaveModelArtifact(e.Guid, model);
            SyncGeneratedClips(e, model, res.Clips);
            Debug.Log($"Imported glTF '{e.RelativePath}': {res.Mesh.VertexCount} verts, {res.Mesh.SubMeshes.Count} sub-meshes, {res.PaletteCount} joints, {res.Bones.Count} bones, {res.Clips.Count} animations, {res.Textures.Count} textures");
            EnsureGpuThumbnail(e);
            return;
        }
        var res2 = ObjImporter.Import(File.ReadAllText(e.FullPath), e.Name, settings);
        SaveMeshArtifact(e.Guid, res2.Mesh);
        EnsureGpuThumbnail(e);
    }

    static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Clip";
        var sb = new StringBuilder();
        foreach (char ch in name.Trim())
        {
            if (ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || ch < 32) sb.Append('_'); else sb.Append(ch);
        }
        string s = sb.ToString().Trim();
        return s.Length == 0 ? "Clip" : s;
    }

    /// <summary>Stable GUID of a skeletal animation clip extracted from a glTF model (deterministic so scene references survive re-imports).</summary>
    public static string GeneratedClipGuid(string modelGuid, string clipName)
    {
        byte[] h = MD5.HashData(Encoding.UTF8.GetBytes("orion-clip:" + modelGuid + ":" + clipName));
        return Convert.ToHexString(h).ToLowerInvariant();
    }

    /// <summary>Stable GUID of a texture extracted from (or packed for) a glTF model — deterministic so embedded materials keep pointing at the same assets.</summary>
    public static string GeneratedTextureGuid(string modelGuid, string key)
    {
        byte[] h = MD5.HashData(Encoding.UTF8.GetBytes("orion-gtex:" + modelGuid + ":" + key));
        return Convert.ToHexString(h).ToLowerInvariant();
    }

    /// <summary>GUID of a project asset file (under Assets/): returns its existing .meta GUID or creates the .meta (the next directory
    /// scan will register and import it). Used by the glTF importer to reference external PNG textures directly instead of copying them.</summary>
    internal static string ExternalAssetGuid(string fullPath, TextureType hintType = TextureType.Default)
    {
        if (string.IsNullOrEmpty(Root) || string.IsNullOrEmpty(fullPath)) return "";
        string full = Path.GetFullPath(fullPath);
        string assets = Path.GetFullPath(AssetsPath) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(assets, StringComparison.OrdinalIgnoreCase)) return "";
        try
        {
            bool hadMeta = File.Exists(full + ".meta");
            string g = EnsureMeta(full);
            if (!hadMeta) _pendingRescan = true; // the newly tracked PNG must be scanned / imported by the next Refresh pass
            // fresh project textures referenced as normal maps get the Normal Map import type (BC5, linear) unless the .meta
            // already carries explicit user settings
            if (hintType == TextureType.NormalMap)
            {
                var mo = ReadMeta(full);
                if (mo != null && mo["settings"] == null)
                {
                    mo["settings"] = new TextureImportSettings { Type = TextureType.NormalMap, Compression = TextureCompressionMode.Auto }.ToJson();
                    WriteMeta(full, mo);
                    s_ImportCache.Remove(RelFromFull(full));
                    _pendingRescan = true;
                }
            }
            return g;
        }
        catch { return ""; }
    }

    const string GltfTexPrefix = "$gltf:";
    const string ExtTexPrefix = "$ext:";

    /// <summary>Replaces the "$gltf:key" / "$ext:guid" placeholders written by the glTF importer with texture asset GUIDs ("" when missing).</summary>
    static void ResolveModelTextureRefs(MaterialData md, Dictionary<string, string> texGuids)
    {
        if (md == null) return;
        string R(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            if (v.StartsWith(ExtTexPrefix, StringComparison.Ordinal)) return v.Substring(ExtTexPrefix.Length);
            if (!v.StartsWith(GltfTexPrefix, StringComparison.Ordinal)) return v;
            return texGuids.TryGetValue(v.Substring(GltfTexPrefix.Length), out var g) ? g : "";
        }
        md.AlbedoMap = R(md.AlbedoMap);
        md.NormalMap = R(md.NormalMap);
        md.OrmMap = R(md.OrmMap);
        md.EmissiveMap = R(md.EmissiveMap);
    }

    /// <summary>Writes / updates the PNG texture assets extracted from a glTF model in "&lt;model folder&gt;/Textures" and removes stale ones
    /// generated by earlier imports of the same model. Existing .meta files keep their user-edited import settings.</summary>
    static Dictionary<string, string> SyncGeneratedTextures(AssetEntry modelEntry, List<GltfTextureOutput> textures)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string dir = (Path.GetDirectoryName(modelEntry.RelativePath) ?? "").Replace('\\', '/');
        string folderRel = dir + "/Textures";
        string folderFull = FullFromRel(folderRel);
        if (textures.Count > 0)
        {
            Directory.CreateDirectory(folderFull);
            EnsureMeta(folderFull);
        }
        var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(folderFull))
        {
            foreach (var metaFile in Directory.GetFiles(folderFull, "*.png.meta"))
            {
                try
                {
                    var mo = JsonNode.Parse(File.ReadAllText(metaFile)) as JsonObject;
                    if ((string)mo?["generatedBy"]?["model"] == modelEntry.Guid)
                        existing[metaFile.Substring(0, metaFile.Length - 5)] = (string)mo?["guid"] ?? "";
                }
                catch { }
            }
        }
        var desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in textures)
        {
            string guid = GeneratedTextureGuid(modelEntry.Guid, t.Key);
            map[t.Key] = guid;
            string stem = t.FileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? t.FileName.Substring(0, t.FileName.Length - 4) : t.FileName;
            string fileName = SanitizeFileName(stem) + ".png";
            string full = Path.Combine(folderFull, fileName);
            if (File.Exists(full + ".meta"))
            {
                try
                {
                    var mo = JsonNode.Parse(File.ReadAllText(full + ".meta")) as JsonObject;
                    string owner = (string)mo?["generatedBy"]?["model"];
                    string existingGuid = (string)mo?["guid"];
                    if (!string.IsNullOrEmpty(owner) && owner != modelEntry.Guid && existingGuid != guid)
                        full = Path.Combine(folderFull, SanitizeFileName(modelEntry.Name + "_" + stem) + ".png");
                }
                catch { }
            }
            desired.Add(full);
            bool writePng = !File.Exists(full);
            if (!writePng)
            {
                var cur = File.ReadAllBytes(full);
                writePng = cur.Length != t.Png.Length || !cur.AsSpan().SequenceEqual(t.Png);
            }
            if (writePng) { File.WriteAllBytes(full, t.Png); _pendingRescan = true; }
            if (!File.Exists(full + ".meta"))
            {
                var meta = new JsonObject
                {
                    ["guid"] = guid,
                    ["importer"] = ".pngImporter",
                    ["importerVersion"] = ImporterVersion,
                    ["generatedBy"] = new JsonObject { ["model"] = modelEntry.Guid, ["key"] = t.Key },
                    ["settings"] = t.Settings.ToJson(),
                };
                File.WriteAllText(full + ".meta", meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                _pendingRescan = true;
            }
        }
        foreach (var kv in existing)
        {
            if (desired.Contains(kv.Key)) continue;
            try
            {
                if (File.Exists(kv.Key)) File.Delete(kv.Key);
                if (File.Exists(kv.Key + ".meta")) File.Delete(kv.Key + ".meta");
                _pendingRescan = true;
            }
            catch { }
        }
        return map;
    }

    /// <summary>Texture assets extracted from (or packed for) a glTF model (empty for OBJ / texture-less models).</summary>
    public static List<AssetEntry> GetGeneratedTextures(string modelGuid)
    {
        var list = new List<AssetEntry>();
        if (string.IsNullOrEmpty(modelGuid)) return list;
        var src = GetEntry(modelGuid);
        if (src == null || src.Kind != AssetKind.Model || !GltfImporter.IsGltfExtension(src.Extension)) return list;
        foreach (var e in Entries)
        {
            if (e.IsFolder || e.Kind != AssetKind.Texture || e.Extension != ".png") continue;
            try
            {
                var mo = ReadMeta(e.FullPath);
                if ((string)mo?["generatedBy"]?["model"] == modelGuid) list.Add(e);
            }
            catch { }
        }
        list.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>Animation clip assets extracted from the given model asset (empty for OBJ models).</summary>
    public static List<AssetEntry> GetGeneratedClips(string modelGuid)
    {
        var list = new List<AssetEntry>();
        if (string.IsNullOrEmpty(modelGuid)) return list;
        var src = GetEntry(modelGuid);
        if (src == null || src.Kind != AssetKind.Model || !GltfImporter.IsGltfExtension(src.Extension)) return list;
        var model = LoadModel(modelGuid);
        if (model != null)
            foreach (var name in model.ClipNames)
            {
                var ce = GetEntry(GeneratedClipGuid(modelGuid, name));
                if (ce != null) list.Add(ce);
            }
        return list;
    }

    /// <summary>Writes / updates the .anim assets extracted from a glTF model next to it ("&lt;model folder&gt;/Animations").</summary>
    static void SyncGeneratedClips(AssetEntry modelEntry, ModelAsset model, List<AnimationClipData> clips)
    {
        string dir = (Path.GetDirectoryName(modelEntry.RelativePath) ?? "").Replace('\\', '/');
        string folderRel = dir + "/Animations";
        string folderFull = FullFromRel(folderRel);
        Directory.CreateDirectory(folderFull);
        EnsureMeta(folderFull);
        // generated clips that currently belong to this model
        var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var metaFile in Directory.GetFiles(folderFull, "*.anim.meta"))
        {
            try
            {
                var mo = JsonNode.Parse(File.ReadAllText(metaFile)) as JsonObject;
                if ((string)mo?["generatedBy"]?["model"] == modelEntry.Guid)
                    existing[metaFile.Substring(0, metaFile.Length - 5)] = (string)mo?["generatedBy"]?["clip"] ?? "";
            }
            catch { }
        }
        var desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in clips)
        {
            string guid = GeneratedClipGuid(modelEntry.Guid, clip.Name);
            string fileName = SanitizeFileName(clip.Name) + ".anim";
            string full = Path.Combine(folderFull, fileName);
            if (File.Exists(full + ".meta"))
            {
                try
                {
                    var mo = JsonNode.Parse(File.ReadAllText(full + ".meta")) as JsonObject;
                    string owner = (string)mo?["generatedBy"]?["model"];
                    string existingGuid = (string)mo?["guid"];
                    if (!string.IsNullOrEmpty(owner) && owner != modelEntry.Guid && existingGuid != guid)
                        full = Path.Combine(folderFull, SanitizeFileName(modelEntry.Name + "_" + clip.Name) + ".anim");
                }
                catch { }
            }
            desired.Add(full);
            string json = clip.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            bool writeClip = !File.Exists(full) || File.ReadAllText(full) != json;
            var meta = new JsonObject
            {
                ["guid"] = guid,
                ["importer"] = ".animImporter",
                ["importerVersion"] = ImporterVersion,
                ["generatedBy"] = new JsonObject { ["model"] = modelEntry.Guid, ["clip"] = clip.Name },
            };
            string metaJson = meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            bool writeMeta = !File.Exists(full + ".meta") || File.ReadAllText(full + ".meta") != metaJson;
            if (writeClip) { File.WriteAllText(full, json); _pendingRescan = true; }
            if (writeMeta) { File.WriteAllText(full + ".meta", metaJson); _pendingRescan = true; }
        }
        foreach (var kv in existing)
        {
            if (desired.Contains(kv.Key)) continue;
            try
            {
                if (File.Exists(kv.Key)) File.Delete(kv.Key);
                if (File.Exists(kv.Key + ".meta")) File.Delete(kv.Key + ".meta");
                _pendingRescan = true;
            }
            catch { }
        }
    }

    static void EnsureMaterialThumbnail(AssetEntry e)
    {
        var data = LoadMaterial(e.Guid);
        if (data != null) data.Name = e.Name;
        EnsureGpuThumbnail(e);
    }

    static void EnsureGpuThumbnail(AssetEntry e)
    {
        if (RgbaThumbnailGenerator == null) return;
        if (File.Exists(ThumbnailPath(e.Guid))) return;
        try
        {
            byte[] rgba = RgbaThumbnailGenerator(e);
            if (rgba != null && rgba.Length == ThumbnailSize * ThumbnailSize * 4)
                File.WriteAllBytes(ThumbnailPath(e.Guid), PngCodec.Encode(ThumbnailSize, ThumbnailSize, rgba));
        }
        catch (Exception ex) { Debug.LogWarning($"Thumbnail generation failed for {e.RelativePath}: {ex.Message}"); }
    }

    public static void GenerateMissingThumbnails()
    {
        // Textures may be scanned after materials, so material thumbnails are refreshed once all assets are known.
        foreach (var e in Entries)
        {
            if (e.IsFolder) continue;
            if (e.Kind == AssetKind.Material)
            {
                string p = ThumbnailPath(e.Guid);
                if (File.Exists(p)) File.Delete(p);
            }
            if ((e.Kind == AssetKind.Model || e.Kind == AssetKind.Material) && !File.Exists(ThumbnailPath(e.Guid)))
                EnsureGpuThumbnail(e);
        }
    }

    // ------------------------------------------------------------------ queries
    public static bool TryGetEntry(string guid, out AssetEntry entry)
    {
        entry = null; if (string.IsNullOrEmpty(guid)) return false;
        lock (s_Lock) return s_ByGuid.TryGetValue(guid, out entry);
    }
    public static AssetEntry GetEntry(string guid) { TryGetEntry(guid, out var e); return e; }
    public static AssetEntry GetEntryByPath(string relPath) { lock (s_Lock) return s_ByPath.TryGetValue(relPath, out var e) ? e : null; }
    public static string GetGuid(string relPath) => GetEntryByPath(relPath)?.Guid ?? "";
    public static string GetPath(string guid) => GetEntry(guid)?.RelativePath ?? "";
    public static List<AssetEntry> GetChildren(string folderRelPath)
    {
        var list = new List<AssetEntry>();
        string prefix = folderRelPath.TrimEnd('/') + "/";
        lock (s_Lock)
        {
            foreach (var e in s_Entries)
            {
                if (e.RelativePath == folderRelPath) continue;
                if (!e.RelativePath.StartsWith(prefix)) continue;
                string rest = e.RelativePath.Substring(prefix.Length);
                if (rest.Contains('/')) continue;
                list.Add(e);
            }
        }
        list.Sort((a, b) => { if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1; return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
        return list;
    }

    // ------------------------------------------------------------------ loaders
    public static Texture2DData LoadTexture(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "tex:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (Texture2DData)c;
        var entry = GetEntry(guid);
        if (entry == null || !File.Exists(entry.FullPath)) return null;
        Texture2DData result = null;
        if (entry.Extension == ".png")
        {
            var (w, h, rgba) = PngCodec.Decode(File.ReadAllBytes(entry.FullPath));
            result = new Texture2DData(entry.Name, w, h, rgba);
        }
        lock (s_Lock) s_LoadCache[key] = result;
        return result;
    }

    /// <summary>Loads the imported texture artifact (mip chain, possibly BC-compressed) for GPU upload.</summary>
    public static TexArtifact LoadTexArtifact(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "texart:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (TexArtifact)c;
        var entry = GetEntry(guid);
        TexArtifact art = entry != null ? TexArtifact.Load(ArtifactPath(guid, ".tex"), true) : null;
        lock (s_Lock) s_LoadCache[key] = art;
        return art;
    }

    /// <summary>Header-only view of the imported texture artifact (format, size, mip count, byte size) for inspectors/tests.</summary>
    public static TexArtifact LoadTexInfo(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "texinfo:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (TexArtifact)c;
        var entry = GetEntry(guid);
        TexArtifact art = entry != null ? TexArtifact.Load(ArtifactPath(guid, ".tex"), false) : null;
        lock (s_Lock) s_LoadCache[key] = art;
        return art;
    }

    public static MeshData LoadMesh(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "mesh:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (MeshData)c;
        var entry = GetEntry(guid);
        if (entry == null) return null;
        MeshData mesh = null;
        if (entry.Kind == AssetKind.Model && GltfImporter.IsGltfExtension(entry.Extension))
        {
            mesh = LoadModel(guid)?.Mesh;
        }
        else
        {
            string art = ArtifactPath(guid, ".mesh");
            mesh = File.Exists(art) ? ReadMeshArtifact(art) : null;
            if (mesh == null && File.Exists(entry.FullPath))
            {
                mesh = ObjImporter.Import(File.ReadAllText(entry.FullPath), entry.Name).Mesh;
                SaveMeshArtifact(guid, mesh);
            }
            if (mesh != null) mesh.Name = entry.Name;
        }
        lock (s_Lock) s_LoadCache[key] = mesh;
        return mesh;
    }

    /// <summary>Loads an imported glTF model (mesh + skeleton + embedded materials + clip names); null for OBJ/unknown assets.</summary>
    public static ModelAsset LoadModel(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "model:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (ModelAsset)c;
        var entry = GetEntry(guid);
        ModelAsset model = null;
        if (entry != null && entry.Kind == AssetKind.Model && GltfImporter.IsGltfExtension(entry.Extension))
        {
            model = ReadModelArtifact(ArtifactPath(guid, ".model"));
            if (model != null) model.Name = entry.Name;
        }
        lock (s_Lock) s_LoadCache[key] = model;
        return model;
    }

    public static RenderPipelineAsset LoadRenderPipeline(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "pipeline:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (RenderPipelineAsset)c;
        var entry = GetEntry(guid);
        if (entry == null || !File.Exists(entry.FullPath)) return null;
        RenderPipelineAsset asset = null;
        try { asset = RenderPipelineAsset.FromJson(JsonNode.Parse(File.ReadAllText(entry.FullPath)) as JsonObject); }
        catch (Exception ex) { Debug.LogError("Bad render pipeline " + entry.RelativePath + ": " + ex.Message); }
        if (asset != null) asset.Name = entry.Name;
        lock (s_Lock) s_LoadCache[key] = asset;
        return asset;
    }

    public static void SaveRenderPipeline(string guid, RenderPipelineAsset asset)
    {
        var entry = GetEntry(guid); if (entry == null || asset == null) return;
        File.WriteAllText(entry.FullPath, asset.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        lock (s_Lock) s_LoadCache.Remove("pipeline:" + guid);
        Debug.Log("Saved render pipeline " + entry.RelativePath);
    }

    public static MaterialData LoadMaterial(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "mat:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (MaterialData)c;
        var entry = GetEntry(guid);
        if (entry == null || !File.Exists(entry.FullPath)) return null;
        MaterialData mat = null;
        try { mat = MaterialData.FromJson(JsonNode.Parse(File.ReadAllText(entry.FullPath)) as JsonObject); } catch (Exception ex) { Debug.LogError("Bad material " + entry.RelativePath + ": " + ex.Message); }
        lock (s_Lock) s_LoadCache[key] = mat;
        return mat;
    }

    public static void SaveMaterial(string guid, MaterialData data)
    {
        var entry = GetEntry(guid); if (entry == null) return;
        File.WriteAllText(entry.FullPath, data.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var fi = new FileInfo(entry.FullPath); s_ImportCache[entry.RelativePath] = (fi.LastWriteTimeUtc.Ticks, fi.Length, ImportHash(entry));
        lock (s_Lock) s_LoadCache.Remove("mat:" + guid);
        SaveImportCache();
    }

    public static ShaderGraphData LoadShaderGraph(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "graph:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (ShaderGraphData)c;
        var entry = GetEntry(guid);
        if (entry == null || !File.Exists(entry.FullPath)) return null;
        ShaderGraphData graph = null;
        try { graph = ShaderGraphData.FromJson(JsonNode.Parse(File.ReadAllText(entry.FullPath)) as JsonObject); }
        catch (Exception ex) { Debug.LogError("Bad shader graph " + entry.RelativePath + ": " + ex.Message); }
        if (graph != null) graph.Name = entry.Name;
        lock (s_Lock) s_LoadCache[key] = graph;
        return graph;
    }

    /// <summary>Writes a Shader Graph asset and invalidates the cached graph + GPU pipelines (fires Imported).</summary>
    public static void SaveShaderGraph(string guid, ShaderGraphData data, bool notify = true)
    {
        var entry = GetEntry(guid); if (entry == null) return;
        if (data.Name != entry.Name) data.Name = entry.Name;
        File.WriteAllText(entry.FullPath, data.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var fi = new FileInfo(entry.FullPath);
        s_ImportCache[entry.RelativePath] = (fi.LastWriteTimeUtc.Ticks, fi.Length, ImportHash(entry));
        lock (s_Lock) s_LoadCache.Remove("graph:" + guid);
        SaveImportCache();
        if (notify) Imported?.Invoke(entry);
    }

    public static AnimationClipData LoadClip(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "clip:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (AnimationClipData)c;
        var entry = GetEntry(guid);
        if (entry == null || !File.Exists(entry.FullPath)) return null;
        AnimationClipData clip = null;
        try { clip = AnimationClipData.FromJson(JsonNode.Parse(File.ReadAllText(entry.FullPath)) as JsonObject); } catch (Exception ex) { Debug.LogError("Bad animation clip: " + ex.Message); }
        if (clip != null) clip.Name = entry.Name;
        lock (s_Lock) s_LoadCache[key] = clip;
        return clip;
    }

    public static void SaveClip(string guid, AnimationClipData clip)
    {
        var entry = GetEntry(guid); if (entry == null) return;
        File.WriteAllText(entry.FullPath, clip.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var fi = new FileInfo(entry.FullPath); s_ImportCache[entry.RelativePath] = (fi.LastWriteTimeUtc.Ticks, fi.Length, ImportHash(entry));
        lock (s_Lock) s_LoadCache.Remove("clip:" + guid);
        SaveImportCache();
    }

    // ---- animator controllers (.controller, AssetKind.Controller)
    public static AnimatorControllerData LoadController(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = "ctrl:" + guid;
        lock (s_Lock) if (s_LoadCache.TryGetValue(key, out var c)) return (AnimatorControllerData)c;
        var entry = GetEntry(guid);
        if (entry == null || !File.Exists(entry.FullPath)) return null;
        AnimatorControllerData data = null;
        try { data = AnimatorControllerData.FromJson(JsonNode.Parse(File.ReadAllText(entry.FullPath)) as JsonObject); }
        catch (Exception ex) { Debug.LogError("Bad animator controller: " + ex.Message); }
        if (data != null) data.Name = entry.Name;
        lock (s_Lock) s_LoadCache[key] = data;
        return data;
    }

    public static void SaveController(string guid, AnimatorControllerData data)
    {
        var entry = GetEntry(guid); if (entry == null || data == null) return;
        File.WriteAllText(entry.FullPath, data.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var fi = new FileInfo(entry.FullPath); s_ImportCache[entry.RelativePath] = (fi.LastWriteTimeUtc.Ticks, fi.Length, ImportHash(entry));
        lock (s_Lock) s_LoadCache.Remove("ctrl:" + guid);
        SaveImportCache();
    }

    /// <summary>Overwrites an asset's text content (used by undo/redo) and invalidates its caches.</summary>
    public static void ReplaceAssetText(string guid, string json)
    {
        var entry = GetEntry(guid);
        if (entry == null || !File.Exists(entry.FullPath)) return;
        File.WriteAllText(entry.FullPath, json);
        var fi = new FileInfo(entry.FullPath);
        s_ImportCache[entry.RelativePath] = (fi.LastWriteTimeUtc.Ticks, fi.Length, ImportHash(entry));
        lock (s_Lock) { s_LoadCache.Remove("mat:" + guid); s_LoadCache.Remove("clip:" + guid); s_LoadCache.Remove("graph:" + guid); s_LoadCache.Remove("ctrl:" + guid); }
        SaveImportCache();
        // shader graphs drive GPU pipelines: let the renderer drop its compiled variant for this asset
        if (entry.Kind == AssetKind.Shader) Imported?.Invoke(entry);
    }

    public static string LoadText(string guid)
    {
        var entry = GetEntry(guid);
        return entry != null && File.Exists(entry.FullPath) ? File.ReadAllText(entry.FullPath) : null;
    }

    // ------------------------------------------------------------------ creation
    static AssetEntry RegisterNewFile(string relPath, string content, bool isBinary = false)
    {
        string full = FullFromRel(relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full));
        if (isBinary) File.WriteAllBytes(full, Convert.FromBase64String(content)); else File.WriteAllText(full, content);
        string guid = EnsureMeta(full);
        var info = new FileInfo(full);
        string ext = info.Extension.ToLowerInvariant();
        var entry = new AssetEntry
        {
            Guid = guid, RelativePath = relPath, FullPath = full, FileName = info.Name, Name = Path.GetFileNameWithoutExtension(full),
            Extension = ext, IsFolder = false, Kind = KindOfExtension(ext)
        };
        lock (s_Lock) { s_Entries.Add(entry); s_ByGuid[guid] = entry; s_ByPath[relPath] = entry; }
        s_ImportCache[relPath] = (info.LastWriteTimeUtc.Ticks, info.Length, ImportHash(entry));
        SaveImportCache();
        return entry;
    }

    public static AssetEntry CreateMaterial(string relPath, MaterialData data)
    {
        var e = RegisterNewFile(relPath, data.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        EnsureGpuThumbnail(e);
        Refreshed?.Invoke();
        return e;
    }
    public static AssetEntry CreateAnimation(string relPath, AnimationClipData clip)
    {
        var e = RegisterNewFile(relPath, clip.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Refreshed?.Invoke();
        return e;
    }
    public static AssetEntry CreateShaderGraph(string relPath, ShaderGraphData graph)
    {
        var e = RegisterNewFile(relPath, graph.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Refreshed?.Invoke();
        return e;
    }
    public static AssetEntry CreateController(string relPath, AnimatorControllerData controller)
    {
        var e = RegisterNewFile(relPath, controller.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Refreshed?.Invoke();
        return e;
    }
    public static AssetEntry CreateText(string relPath, string content)
    {
        var e = RegisterNewFile(relPath, content);
        Refreshed?.Invoke();
        return e;
    }
    public static AssetEntry CreateTexture(string relPath, Texture2DData tex)
    {
        string full = FullFromRel(relPath); Directory.CreateDirectory(Path.GetDirectoryName(full));
        File.WriteAllBytes(full, PngCodec.Encode(tex.Width, tex.Height, tex.Rgba));
        string guid = EnsureMeta(full);
        var info = new FileInfo(full);
        var entry = new AssetEntry
        {
            Guid = guid, RelativePath = relPath, FullPath = full, FileName = info.Name, Name = Path.GetFileNameWithoutExtension(full),
            Extension = ".png", IsFolder = false, Kind = AssetKind.Texture
        };
        lock (s_Lock) { s_Entries.Add(entry); s_ByGuid[guid] = entry; s_ByPath[relPath] = entry; }
        s_ImportCache[relPath] = (info.LastWriteTimeUtc.Ticks, info.Length, ImportHash(entry));
        try { Import(entry); } catch { }
        SaveImportCache();
        Refreshed?.Invoke();
        return entry;
    }
    public static AssetEntry CreateScene(string relPath, string sceneJson)
    {
        var e = RegisterNewFile(relPath, sceneJson);
        Refreshed?.Invoke();
        return e;
    }
    public static void CreateFolder(string relPath)
    {
        string full = FullFromRel(relPath); Directory.CreateDirectory(full); EnsureMeta(full); Refresh();
    }

    // ------------------------------------------------------------------ mesh / model artifacts (version 2: skinned vertices with joints + weights)
    static void WriteMeshBinary(BinaryWriter bw, MeshData mesh)
    {
        bw.Write(mesh.Name ?? "Mesh");
        bw.Write(mesh.Vertices.Length);
        var vbytes = MemoryMarshal.AsBytes(mesh.Vertices.AsSpan());
        bw.Write(vbytes.Length); bw.Write(vbytes);
        bw.Write(mesh.Indices.Length);
        var ibytes = MemoryMarshal.AsBytes(mesh.Indices.AsSpan());
        bw.Write(ibytes.Length); bw.Write(ibytes);
        bw.Write(mesh.Bounds.center.x); bw.Write(mesh.Bounds.center.y); bw.Write(mesh.Bounds.center.z);
        bw.Write(mesh.Bounds.extents.x); bw.Write(mesh.Bounds.extents.y); bw.Write(mesh.Bounds.extents.z);
        bw.Write(mesh.SubMeshes.Count);
        foreach (var s in mesh.SubMeshes) { bw.Write(s.IndexStart); bw.Write(s.IndexCount); bw.Write(s.Name ?? ""); bw.Write(s.MaterialIndex); }
        // morph targets (mesh format v3): name + per-vertex position/normal delta arrays
        bw.Write(mesh.MorphTargets.Count);
        foreach (var mt in mesh.MorphTargets)
        {
            bw.Write(mt.Name ?? "");
            var pd = mt.PositionDeltas ?? Array.Empty<Vector3>();
            bw.Write(pd.Length);
            if (pd.Length > 0) { var pb = MemoryMarshal.AsBytes(pd.AsSpan()); bw.Write(pb.Length); bw.Write(pb); }
            var nd = mt.NormalDeltas ?? Array.Empty<Vector3>();
            bw.Write(nd.Length);
            if (nd.Length > 0) { var nb = MemoryMarshal.AsBytes(nd.AsSpan()); bw.Write(nb.Length); bw.Write(nb); }
        }
    }

    static MeshData ReadMeshBinary(BinaryReader br, bool hasMorph)
    {
        var mesh = new MeshData { Name = br.ReadString() };
        br.ReadInt32();
        int vlen = br.ReadInt32();
        byte[] vb = br.ReadBytes(vlen);
        mesh.Vertices = MemoryMarshal.Cast<byte, Vertex>(vb).ToArray();
        br.ReadInt32();
        int ilen = br.ReadInt32();
        byte[] ib = br.ReadBytes(ilen);
        mesh.Indices = MemoryMarshal.Cast<byte, uint>(ib).ToArray();
        Vector3 c = new(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
        Vector3 e = new(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
        mesh.Bounds = new Bounds(c, e * 2f);
        int sc = br.ReadInt32();
        for (int i = 0; i < sc; i++) mesh.SubMeshes.Add(new SubMesh { IndexStart = br.ReadInt32(), IndexCount = br.ReadInt32(), Name = br.ReadString(), MaterialIndex = br.ReadInt32() });
        if (hasMorph)
        {
            int mc = br.ReadInt32();
            for (int m = 0; m < mc; m++)
            {
                var mt = new MorphTarget { Name = br.ReadString() };
                int pn = br.ReadInt32();
                if (pn > 0) { int plen = br.ReadInt32(); mt.PositionDeltas = MemoryMarshal.Cast<byte, Vector3>(br.ReadBytes(plen)).ToArray(); }
                int nn = br.ReadInt32();
                if (nn > 0) { int nlen = br.ReadInt32(); mt.NormalDeltas = MemoryMarshal.Cast<byte, Vector3>(br.ReadBytes(nlen)).ToArray(); }
                mesh.MorphTargets.Add(mt);
            }
        }
        return mesh;
    }

    public static void SaveMeshArtifact(string guid, MeshData mesh)
    {
        Directory.CreateDirectory(ArtifactDir);
        using var fs = new FileStream(ArtifactPath(guid, ".mesh"), FileMode.Create);
        using var bw = new BinaryWriter(fs);
        bw.Write(3); // version (3 = with morph targets)
        WriteMeshBinary(bw, mesh);
    }

    public static MeshData ReadMeshArtifact(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            using var br = new BinaryReader(fs);
            int ver = br.ReadInt32(); if (ver != 2 && ver != 3) return null;
            return ReadMeshBinary(br, ver >= 3);
        }
        catch { return null; }
    }

    public static void SaveModelArtifact(string guid, ModelAsset model)
    {
        Directory.CreateDirectory(ArtifactDir);
        using var fs = new FileStream(ArtifactPath(guid, ".model"), FileMode.Create);
        using var bw = new BinaryWriter(fs);
        bw.Write(2); // version (2 = mesh payload with morph targets)
        bw.Write(model.ToMetaJson().ToJsonString());
        WriteMeshBinary(bw, model.Mesh);
    }

    public static ModelAsset ReadModelArtifact(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            using var br = new BinaryReader(fs);
            int ver = br.ReadInt32(); if (ver != 1 && ver != 2) return null;
            string meta = br.ReadString();
            var model = ModelAsset.FromMetaJson(JsonNode.Parse(meta) as JsonObject);
            model.Mesh = ReadMeshBinary(br, ver >= 2);
            return model;
        }
        catch (Exception ex) { Debug.LogWarning("Bad model artifact " + path + ": " + ex.Message); return null; }
    }

    // ------------------------------------------------------------------ import cache
    static void LoadImportCache()
    {
        s_ImportCache.Clear();
        string path = Path.Combine(LibraryPath, "ImportCache.json");
        if (!File.Exists(path)) return;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject root)
                foreach (var kv in root)
                {
                    var o = kv.Value as JsonObject; if (o == null) continue;
                    s_ImportCache[kv.Key] = ((long)o["mtime"], (long)o["size"], (string)o["hash"] ?? "");
                }
        }
        catch { }
    }

    static void SaveImportCache()
    {
        if (string.IsNullOrEmpty(Root)) return;
        var root = new JsonObject();
        foreach (var kv in s_ImportCache) root[kv.Key] = new JsonObject { ["mtime"] = kv.Value.mtime, ["size"] = kv.Value.size, ["hash"] = kv.Value.hash };
        try { Directory.CreateDirectory(LibraryPath); File.WriteAllText(Path.Combine(LibraryPath, "ImportCache.json"), root.ToJsonString()); } catch { }
    }
}
