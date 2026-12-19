using System.Globalization;
using System.Text.Json.Nodes;

namespace Orion.Assets;

// ====================================================================== texture import settings (Unity TextureImporter equivalent)
/// <summary>How the texture is sampled by the PBR shader (3D-only engine: no sprites/cursors).</summary>
public enum TextureType
{
    /// <summary>sRGB colour texture (albedo / emission).</summary>
    Default = 0,
    /// <summary>Tangent-space normal map: linear data, compressed as 2-channel BC5.</summary>
    NormalMap = 1,
    /// <summary>Linear data (ORM / masks): no sRGB decode, opaque RGB compression.</summary>
    LinearData = 2,
    /// <summary>UI / unprocessed: RGBA8, no mipmaps, never block-compressed.</summary>
    UI = 3,
}

public enum TextureWrapMode { Repeat = 0, Clamp = 1, Mirror = 2 }
public enum TextureFilterMode { Point = 0, Bilinear = 1, Trilinear = 2 }
/// <summary>Block-compression preference. Auto picks the format from the texture type, alpha usage and graphics backend.</summary>
public enum TextureCompressionMode { Auto = 0, None = 1, BC1 = 2, BC3 = 3, BC4 = 4, BC5 = 5 }

public sealed class TextureImportSettings
{
    public TextureType Type = TextureType.Default;
    public TextureCompressionMode Compression = TextureCompressionMode.Auto;
    public int MaxSize = 2048;
    public bool GenerateMipmaps = true;
    public TextureWrapMode Wrap = TextureWrapMode.Repeat;
    public TextureFilterMode Filter = TextureFilterMode.Trilinear;
    public int AnisoLevel = 4;

    public static readonly int[] MaxSizeOptions = { 128, 256, 512, 1024, 2048, 4096 };
    public static readonly int[] AnisoOptions = { 1, 2, 4, 8, 16 };
    public static readonly string[] TypeNames = { "Default (Color)", "Normal Map", "Linear Data", "UI" };
    public static readonly string[] CompressionNames = { "Automatic", "None (RGBA8)", "BC1 (DXT1)", "BC3 (DXT5)", "BC4 (R)", "BC5 (RG / Normal)" };
    public static readonly string[] WrapNames = { "Repeat", "Clamp", "Mirror" };
    public static readonly string[] FilterNames = { "Point (nearest)", "Bilinear", "Trilinear" };

    /// <summary>sRGB sampling is implied by the texture type (normal maps / masks must stay linear).</summary>
    public bool Srgb => Type == TextureType.Default || Type == TextureType.UI;

    public TextureImportSettings Clone() => (TextureImportSettings)MemberwiseClone();

    public string Hash() => $"{Type}|{Compression}|{MaxSize}|{GenerateMipmaps}|{Wrap}|{Filter}|{AnisoLevel}";

    public JsonObject ToJson() => new()
    {
        ["textureType"] = Type.ToString(),
        ["compression"] = Compression.ToString(),
        ["maxSize"] = MaxSize,
        ["mipmaps"] = GenerateMipmaps,
        ["wrapMode"] = Wrap.ToString(),
        ["filterMode"] = Filter.ToString(),
        ["anisoLevel"] = AnisoLevel,
    };

    public static TextureImportSettings FromJson(JsonObject o)
    {
        var s = new TextureImportSettings();
        if (o == null) return s;
        if (o["textureType"] != null && Enum.TryParse<TextureType>((string)o["textureType"], true, out var tt)) s.Type = tt;
        if (o["compression"] != null && Enum.TryParse<TextureCompressionMode>((string)o["compression"], true, out var cm)) s.Compression = cm;
        if (o["maxSize"] != null) s.MaxSize = Math.Clamp((int)o["maxSize"], 32, 8192);
        if (o["mipmaps"] != null) s.GenerateMipmaps = (bool)o["mipmaps"];
        if (o["wrapMode"] != null && Enum.TryParse<TextureWrapMode>((string)o["wrapMode"], true, out var wm)) s.Wrap = wm;
        if (o["filterMode"] != null && Enum.TryParse<TextureFilterMode>((string)o["filterMode"], true, out var fm)) s.Filter = fm;
        if (o["anisoLevel"] != null) s.AnisoLevel = Math.Clamp((int)o["anisoLevel"], 1, 16);
        if (s.Type == TextureType.UI) s.GenerateMipmaps = false;
        return s;
    }
}

// ====================================================================== model import settings (ModelImporter equivalent)
public enum ModelNormalMode { Import = 0, Calculate = 1 }

public sealed class ModelImportSettings
{
    public float Scale = 1f;
    /// <summary>Import: keep normals from the file (recomputed only when missing). Calculate: always recompute smooth normals.</summary>
    public ModelNormalMode Normals = ModelNormalMode.Import;
    public bool GenerateTangents = true;

    public static readonly string[] NormalModeNames = { "Import", "Calculate" };

    public ModelImportSettings Clone() => (ModelImportSettings)MemberwiseClone();

    public string Hash() => string.Create(CultureInfo.InvariantCulture, $"scale={Scale:0.#####}|normals={Normals}|tangents={GenerateTangents}");

    public JsonObject ToJson() => new()
    {
        ["scaleFactor"] = Scale, ["normals"] = Normals.ToString(), ["tangents"] = GenerateTangents,
    };

    public static ModelImportSettings FromJson(JsonObject o)
    {
        var s = new ModelImportSettings();
        if (o == null) return s;
        if (o["scaleFactor"] != null) s.Scale = Math.Clamp((float)o["scaleFactor"], 0.0001f, 1000f);
        if (o["normals"] != null && Enum.TryParse<ModelNormalMode>((string)o["normals"], true, out var nm)) s.Normals = nm;
        if (o["tangents"] != null) s.GenerateTangents = (bool)o["tangents"];
        return s;
    }
}

// ====================================================================== animation clip import settings (Animation importer equivalent)
public sealed class AnimationImportSettings
{
    public bool Loop = true;
    /// <summary>When true, "Apply" bakes every curve to linear keys sampled at <see cref="SampleRate"/> fps.</summary>
    public bool ResampleCurves = false;
    public float SampleRate = 60f;

    public static readonly float[] SampleRateOptions = { 24f, 30f, 60f, 120f };

    public AnimationImportSettings Clone() => (AnimationImportSettings)MemberwiseClone();

    public string Hash() => string.Create(CultureInfo.InvariantCulture, $"loop={Loop}|resample={ResampleCurves}|rate={SampleRate:0.##}");

    public JsonObject ToJson() => new() { ["loop"] = Loop, ["resampleCurves"] = ResampleCurves, ["sampleRate"] = SampleRate };

    public static AnimationImportSettings FromJson(JsonObject o)
    {
        var s = new AnimationImportSettings();
        if (o == null) return s;
        if (o["loop"] != null) s.Loop = (bool)o["loop"];
        if (o["resampleCurves"] != null) s.ResampleCurves = (bool)o["resampleCurves"];
        if (o["sampleRate"] != null) s.SampleRate = Math.Clamp((float)o["sampleRate"], 1f, 240f);
        return s;
    }
}
