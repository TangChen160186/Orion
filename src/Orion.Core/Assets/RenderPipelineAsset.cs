using System.Text.Json.Nodes;

namespace Orion;

/// <summary>One quality tier of a <see cref="RenderPipelineAsset"/> (Unity RenderPipelineAsset / QualitySettings analogue).</summary>
public sealed class RenderQualityLevel
{
    public string Name = "High";
    public int ShadowResolution = 2048;
    public float ShadowDistance = 45f;
    public int CascadeCount = 4;
    public bool PointShadows = true;
    public int PointShadowResolution = 512;
    public bool Ssao = true;
    public bool Bloom = true;
    public bool Taa = false;
    public bool AutoExposure = false;
    public bool Ssr = false;
    public bool Instancing = true;
    public bool HiZOcclusion = true;
    public float Exposure = 0.94f;
    public float SsaoIntensity = 0.95f;
    public float BloomIntensity = 0.65f;

    public JsonObject ToJson() => new()
    {
        ["name"] = Name, ["shadowResolution"] = ShadowResolution, ["shadowDistance"] = ShadowDistance, ["cascadeCount"] = CascadeCount,
        ["pointShadows"] = PointShadows, ["pointShadowResolution"] = PointShadowResolution, ["ssao"] = Ssao, ["bloom"] = Bloom,
        ["taa"] = Taa, ["autoExposure"] = AutoExposure, ["ssr"] = Ssr, ["instancing"] = Instancing, ["hiZOcclusion"] = HiZOcclusion,
        ["exposure"] = Exposure, ["ssaoIntensity"] = SsaoIntensity, ["bloomIntensity"] = BloomIntensity,
    };

    public static RenderQualityLevel FromJson(JsonObject o)
    {
        var q = new RenderQualityLevel();
        if (o == null) return q;
        q.Name = (string)o["name"] ?? q.Name;
        if (o["shadowResolution"] != null) q.ShadowResolution = (int)o["shadowResolution"];
        if (o["shadowDistance"] != null) q.ShadowDistance = (float)o["shadowDistance"];
        if (o["cascadeCount"] != null) q.CascadeCount = (int)o["cascadeCount"];
        if (o["pointShadows"] != null) q.PointShadows = (bool)o["pointShadows"];
        if (o["pointShadowResolution"] != null) q.PointShadowResolution = (int)o["pointShadowResolution"];
        if (o["ssao"] != null) q.Ssao = (bool)o["ssao"];
        if (o["bloom"] != null) q.Bloom = (bool)o["bloom"];
        if (o["taa"] != null) q.Taa = (bool)o["taa"];
        if (o["autoExposure"] != null) q.AutoExposure = (bool)o["autoExposure"];
        if (o["ssr"] != null) q.Ssr = (bool)o["ssr"];
        if (o["instancing"] != null) q.Instancing = (bool)o["instancing"];
        if (o["hiZOcclusion"] != null) q.HiZOcclusion = (bool)o["hiZOcclusion"];
        if (o["exposure"] != null) q.Exposure = (float)o["exposure"];
        if (o["ssaoIntensity"] != null) q.SsaoIntensity = (float)o["ssaoIntensity"];
        if (o["bloomIntensity"] != null) q.BloomIntensity = (float)o["bloomIntensity"];
        return q;
    }
}

/// <summary>Render pipeline asset (.renderpipeline): named quality tiers that override RenderSettings per view.</summary>
public sealed class RenderPipelineAsset
{
    public string Name = "Default Pipeline";
    public int DefaultQuality = 2;
    public readonly List<RenderQualityLevel> Levels = new();

    public RenderQualityLevel LevelAt(int index)
    {
        if (Levels.Count == 0) return null;
        return Levels[Math.Clamp(index, 0, Levels.Count - 1)];
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["name"] = Name, ["defaultQuality"] = DefaultQuality };
        var la = new JsonArray();
        foreach (var l in Levels) la.Add(l.ToJson());
        o["qualityLevels"] = la;
        return o;
    }

    public static RenderPipelineAsset FromJson(JsonObject o)
    {
        var a = new RenderPipelineAsset();
        if (o == null) return a;
        a.Name = (string)o["name"] ?? a.Name;
        if (o["defaultQuality"] != null) a.DefaultQuality = (int)o["defaultQuality"];
        if (o["qualityLevels"] is JsonArray la)
            foreach (var ln in la) if (ln is JsonObject lo) a.Levels.Add(RenderQualityLevel.FromJson(lo));
        return a;
    }
}
