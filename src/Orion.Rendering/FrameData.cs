using System.Runtime.InteropServices;
using Orion.Assets;

namespace Orion.Rendering;

/// <summary>Per-frame camera/cluster/lighting constants. Layout must match FrameUniforms in Common.wgsl (1264 bytes inside a 1280-byte uniform buffer).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct FrameUniforms
{
    public Matrix4x4 ViewProj;
    public Matrix4x4 InvViewProj;
    public Matrix4x4 View;
    public Matrix4x4 Proj;
    public Vector4 CameraPos;       // xyz pos, w time
    public Vector4 CameraFwd;       // xyz fwd, w near
    public Vector4 SunDir;          // xyz to sun, w valid
    public Vector4 SunColor;        // rgb, w
    public Vector4 Ambient;         // rgb ambient multiplier, w fog density
    public Vector4 ClusterParams;   // gridX, gridY, gridZ, maxLights
    public Vector4 ClusterParams2;  // clusterFar, lightCount, cascadeCount, 0
    public Vector4 ScreenParams;    // w, h, 1/w, 1/h
    public Vector4 Misc;            // time, shadowEnabled, shadowStrength, 0
    public Vector4 CascadeSplits;   // far view depth per cascade
    public Vector4 CameraRight;     // xyz right, w far
    public Vector4 CameraUp;        // xyz up, w ortho
    public Matrix4x4 Cascade0, Cascade1, Cascade2, Cascade3;
    public Vector4 CascadeTexel;    // world size of one texel per cascade
    public Vector4 Pad;
    public Matrix4x4 LocalShadow0, LocalShadow1, LocalShadow2, LocalShadow3;
    public Vector4 LocalShadowCount; // x = number of active local light shadow slots (0..4)
    public Vector4 EnvParams;        // x = environment intensity, y = rotation radians, z = 1 when an .hdr environment is bound, w = max env mip
    public Vector4 Sh0, Sh1, Sh2, Sh3, Sh4, Sh5, Sh6, Sh7, Sh8; // SH9 irradiance coefficients (rgb in xyz), zero when no environment
    public Vector4 FogParams;        // x = height fog density at base height, y = base height, z = falloff, w = unused
    public Vector4 DebugParams;      // x = Rendering Debugger view (0 off), yzw = reserved
    public Matrix4x4 PrevViewProj;   // previous frame camera view-projection (TAA camera reprojection)
}

[StructLayout(LayoutKind.Sequential)]
public struct LightData
{
    public Vector4 PosRange;
    public Vector4 ColorIntensity;
    public Vector4 DirType;
    public Vector4 SpotParams;
}

[StructLayout(LayoutKind.Sequential)]
public struct ObjectUniforms
{
    public Matrix4x4 Model;
    public Matrix4x4 NormalMatrix;
    public Vector4 Tint;
    public Vector4 P0, P1, P2, P3, P4, P5, P6;
}

[StructLayout(LayoutKind.Sequential)]
public struct MaterialUniforms
{
    public Vector4 BaseColor;
    public Vector4 Emission;
    public Vector4 Pbr;       // metallic, roughness, normalScale, occlusionStrength
    public Vector4 UvParams;  // tiling.xy, offset.xy
    public Vector4 Flags;     // useNormal, useOrm, alphaCutoff, 0
}

[StructLayout(LayoutKind.Sequential)]
public struct ShadowUniforms
{
    public Matrix4x4 LightViewProj;
    public Vector4 Params;
    public Vector4 Pad0;
    public Vector4 Pad1;
    public Vector4 Pad2;
    public Vector4 Pad3;
    public Vector4 Pad4;
    public Vector4 Pad5;
    public Vector4 Pad6;
    public Vector4 Pad7;
    public Vector4 Pad8;
    public Vector4 Pad9;
    public Vector4 Pad10;
}

[StructLayout(LayoutKind.Sequential)]
public struct DecalUniforms
{
    public Matrix4x4 World;
    public Matrix4x4 WorldToLocal;
    public Vector4 Color;
    public Vector4 Params; // x = normal strength, y = edge fade
}

[StructLayout(LayoutKind.Sequential)]
public struct ParticleUniforms
{
    public Vector4 Origin, Gravity, Emit, SizeParams, ColorStart, ColorEnd;
}

public static class RenderConst
{
    public const int ClusterGridX = 16;
    public const int ClusterGridY = 9;
    public const int ClusterGridZ = 24;
    public const int ClusterCount = ClusterGridX * ClusterGridY * ClusterGridZ;
    public const int MaxLightsPerCluster = 32;
    public const int MaxLights = 64;
    public const int MaxObjects = 1024;
    public const int ObjectStride = 256;
    /// <summary>Joint palette width per skinned object (matrices uploaded into the GPU skin palette storage buffer).</summary>
    public const int MaxJointsPerSkin = 128;
}

public sealed class RenderSettings
{
    public bool Shadows = true;
    public int ShadowResolution = 2048;
    public float ShadowDistance = 45f;
    public int CascadeCount = 4;
    public float ShadowStrength = 0.92f;
    public float AmbientStrength = 0.42f;
    public float FogDensity = 0.0065f;
    /// <summary>Height fog density at <see cref="HeightFogBaseHeight"/> (0 = off). Combined with the uniform FogDensity.</summary>
    public float HeightFogDensity = 0f;
    public float HeightFogBaseHeight = 0f;
    public float HeightFogFalloff = 0.25f;

    /// <summary>AssetDatabase GUID of an equirectangular .hdr environment map (empty = procedural sky).</summary>
    public string EnvironmentGuid = "";
    public float EnvironmentIntensity = 1.0f;
    /// <summary>Yaw rotation of the environment / sky in degrees.</summary>
    public float EnvironmentRotation = 0f;

    /// <summary>Tone mapping operator: 0 = ACES filmic, 1 = Khronos PBR Neutral, 2 = Reinhard.</summary>
    public int TonemapMode = 0;

    public bool PointShadows = true;
    public int PointShadowResolution = 512;

    // ---- R4: temporal & post-processing
    public bool Taa = false;
    public float TaaBlend = 0.12f;
    public bool AutoExposure = false;
    public float AutoExposureKey = 0.18f, AutoExposureMin = 0.15f, AutoExposureMax = 6f, AutoExposureSpeed = 2.5f;
    public bool Ssr = false;
    public float SsrIntensity = 0.85f, SsrMaxDistance = 16f, SsrSteps = 28f, SsrThickness = 0.22f;
    /// <summary>AssetDatabase GUID of an Adobe/Resolve .cube 3D LUT applied in the tonemapper (empty = none).</summary>
    public string LutGuid = "";
    public float LutIntensity = 1f;

    // ---- R6: Rendering Debugger view (0 off, 1 albedo, 2 normal, 3 roughness, 4 metallic, 5 AO, 6 emission, 7 lighting only)
    public int DebugView = 0;
    // ---- R5: automatic GPU instancing of identical static opaque draws
    public bool Instancing = true;
    // ---- R5: depth prepass + Hi-Z occlusion culling + GPU-driven indirect draws
    public bool HiZOcclusion = true;

    // ---- R6: material ecosystem
    /// <summary>AssetDatabase GUID of a post-process Shader Graph (shaderType "post"), applied on HDR color before bloom/tonemap.</summary>
    public string PostGraphGuid = "";
    /// <summary>AssetDatabase GUID of a procedural sky Shader Graph (shaderType "sky"); drives the skybox and captures the IBL environment.</summary>
    public string SkyGraphGuid = "";

    public bool Ssao = true;
    public float SsaoRadius = 0.55f;
    public float SsaoIntensity = 1.15f;
    public float SsaoBias = 0.025f;

    public bool Bloom = true;
    public float BloomThreshold = 1.05f;
    public float BloomKnee = 0.55f;
    public float BloomIntensity = 0.65f;

    public float Exposure = 1.0f;
    public float Contrast = 1.05f;
    public float Saturation = 1.06f;
    public float Vignette = 0.32f;
    public float Temperature = 0.0f;

    public bool Fxaa = true;
    public bool ShowGrid = false;
    /// <summary>Bit mask of GameObject layers that are rendered (bit N = layer N). Scene view clears bits hidden through the Layers menu.</summary>
    public uint VisibleLayers = 0xFFFFFFFF;
    /// <summary>When set (Scene view only), the object's silhouette gets a rendered orange selection outline.</summary>
    public GameObject SelectionObject;
    /// <summary>Optional multi-selection set: every listed object gets a silhouette outline (falls back to SelectionObject when empty).</summary>
    public List<GameObject> SelectionObjects;
    public float SelectionThickness = 1.7f;
    public Color GridColor = new(0.45f, 0.48f, 0.52f, 1f);
    public Color ClearColor = new(0.05f, 0.06f, 0.09f, 1f);

    /// <summary>Applies a render pipeline quality tier (RenderPipelineAsset) on top of this settings object.</summary>
    public void ApplyQuality(RenderQualityLevel q)
    {
        if (q == null) return;
        ShadowResolution = q.ShadowResolution; ShadowDistance = q.ShadowDistance; CascadeCount = q.CascadeCount;
        PointShadows = q.PointShadows; PointShadowResolution = q.PointShadowResolution;
        Ssao = q.Ssao; SsaoIntensity = q.SsaoIntensity; Bloom = q.Bloom; BloomIntensity = q.BloomIntensity;
        Taa = q.Taa; AutoExposure = q.AutoExposure; Ssr = q.Ssr; Instancing = q.Instancing; HiZOcclusion = q.HiZOcclusion;
        Exposure = q.Exposure;
    }

    public RenderSettings Clone() => (RenderSettings)MemberwiseClone();
}
