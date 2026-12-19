using System.Runtime.InteropServices;
using Silk.NET.WebGPU;
using Orion.Assets;
using static Orion.Rendering.RenderConst;

namespace Orion.Rendering;

public enum RenderViewId { SceneView = 0, GameView = 1 }

public sealed class RenderResult
{
    public GpuTexture Final;
    public GpuTexture Ldr;
    public int Width, Height;
    public int DrawCalls, PassesExecuted, VisibleObjects, CulledObjects, Lights, PointShadowLights;
    public float LastGpuTimeMs;
    public string[] PassNames = Array.Empty<string>();
    // R5 GPU-driven stats
    public int InstancedGroups, InstancedDraws, SavedDrawCalls;
    public int OcclusionTested, OcclusionCulled;
    public ulong VertexBytesUploaded;
    public bool PostGraphUsed, SkyGraphUsed;
}

/// <summary>
/// Forward+ scene renderer built on the RenderGraph: shadow cascades -> depth prepass -> SSAO -> opaque PBR ->
/// transparent -> skybox -> editor grid -> bloom chain -> ACES tonemap -> FXAA.
/// </summary>
public sealed unsafe partial class SceneRenderer : IDisposable
{
    // layouts
    GpuBindGroupLayout LFrame, LFrameOnly, LFrameSky, LCluster, LMaterial, LObjectDyn, LShadowFrameDyn, LShadowTex, LSkin;
    GpuBindGroupLayout LSsao, LSsaoBlur, LSsaoApply, LOutline, LBloom, LTonemap, LFxaa, LTaa, LSsr, LExpHist, LExpAdapt, LHiZDepth, LHiZDown, LHiZOccl;
    PipelineLayout* PL_Pbr, PL_Shadow, PL_Cluster, PL_Skybox, PL_Grid, PL_Depth, PL_Ssao, PL_SsaoBlur, PL_SsaoApply, PL_Outline, PL_Bloom, PL_Tonemap, PL_Fxaa, PL_Taa, PL_Ssr, PL_ExpHist, PL_ExpAdapt, PL_HiZDepth, PL_HiZDown, PL_HiZOccl;
    PipelineLayout* PL_GraphShadow, PL_GraphDepth;
    // pipelines
    RenderPipeline* _pbrOpaque, _pbrTransparent, _pbrOpaqueDS, _pbrTransparentDS, _shadowDepth, _shadowDepthDS, _pointShadow, _pointShadowDS, _depthPipe, _skybox, _grid, _ssao, _ssaoBlur, _ssaoApply, _selMask, _outline, _bloomPrefilter, _bloomDown, _bloomUp, _tonemap, _fxaa, _taa, _ssr;
    ComputePipeline* _clusterPipe, _expHistPipe, _expAdaptPipe, _hizDepthPipe, _hizDownPipe, _hizOcclPipe;
    VertexBufferLayout _meshLayout;

    // default textures
    GpuTexture _whiteR8, _whiteSrgb, _blackSrgb, _flatNormal, _whiteOrm, _dummyDepth, _dummyEnv, _dummyPointShadow, _dummyLut;
    sealed class EnvGpu { public GpuTexture Tex; public int Mips; public Vector4[] ShV = new Vector4[9]; public string Error = ""; }
    readonly Dictionary<string, EnvGpu> _envs = new();
    sealed class LutGpu { public GpuTexture Tex; public int Size; public string Error = ""; }
    readonly Dictionary<string, LutGpu> _luts = new();
    /// <summary>Number of point light cube shadow slots rendered by the last RenderView call (0..2).</summary>
    public int LastPointShadowLights { get; private set; }
    // temp bind groups deferred release
    readonly List<IntPtr> _tempBgs = new();

    sealed class MeshGpu
    {
        public GpuBuffer Vb, Ib; public uint IndexCount; public Bounds Bounds; public bool Valid; public int VertexCount; public ulong VertexBytes;
    }
    public const int GpuVertexStride = 36;

    [StructLayout(LayoutKind.Sequential)]
    struct DrawIndexedIndirectArgs { public uint indexCount, instanceCount, firstIndex; public int baseVertex; public uint firstInstance; }
    readonly Vector4[] _drawInfos = new Vector4[MaxObjects];
    readonly DrawIndexedIndirectArgs[] _indirectArgs = new DrawIndexedIndirectArgs[MaxObjects];

    sealed class MaterialGpu
    {
        public string Hash = "";
        public GpuBuffer Ubo; public BindGroup* Bg;
        public GpuTexture AlbedoTex, NormalTex, OrmTex, EmissiveTex;
        public bool Transparent, DoubleSided, StandardCutout;
        /// <summary>Compiled Shader Graph used by this material (null = built-in Standard PBR shader).</summary>
        public GraphShaderGpu Graph;
        /// <summary>Resolved graph render state (render_mode keywords + material flags); default for Standard materials.</summary>
        public GraphRenderConfig Cfg;
    }

    sealed class ViewState
    {
        public GpuBuffer FrameUbo, LightsBuf, CountsBuf, IndicesBuf, ObjectUbo, ObjectStore, ShadowUbo, LocalShadowUbo, ParamsUbo, SkinBuf, MorphBuf;
        public BindGroup* ClusterComputeBg; public BindGroup* FrameBgPbr; public BindGroup* FrameBgSingle; public BindGroup* ObjectBg; public BindGroup* ShadowFrameBg; public BindGroup* LocalShadowFrameBg; public BindGroup* SkinBg;
        public GpuBuffer OutlineUbo, PointShadowUbo;
        public BindGroup* FrameBgSky; public BindGroup* PointShadowFrameBg; public GpuTexture EnvTexBound;
        public GpuTexture FxaaTex, OutlineTex, FinalTex, LdrTex; public GpuTexture[] ShadowTex = new GpuTexture[4]; public GpuTexture[] LocalShadowTex = new GpuTexture[4]; public GpuTexture[] PointShadowTex = new GpuTexture[2];
        // R4: temporal anti-aliasing history + histogram auto exposure state
        public GpuTexture TaaTex; public Matrix4x4 PrevViewProj; public bool HasPrevView; public int TaaFrames, TaaW, TaaH;
        public GpuBuffer ExpPartial, ExpState, ExpParamUbo; public int ExpFrames, ExpW, ExpH; public float LastExpTime;
        // R5: GPU-driven indirect args, per-draw bounding spheres for Hi-Z occlusion, atomic occluded counter
        public GpuBuffer IndirectArgs, DrawInfoBuf, OcclusionCounter;
        public GpuBuffer DecalUbo, ParticleUbo;
    }

    readonly ViewState[] _views = { new ViewState(), new ViewState() };
    readonly int[] _lastW = { -1, -1 }, _lastH = { -1, -1 };
    readonly Dictionary<string, MeshGpu> _meshes = new();
    readonly Dictionary<string, MeshGpu> _modelMeshes = new();
    readonly Dictionary<string, MaterialGpu> _materials = new();
    readonly Dictionary<string, GpuTexture> _textures = new();
    MaterialGpu _defaultMaterial;
    LightData[] _lightData = new LightData[MaxLights];
    readonly ObjectUniforms[] _objectData = new ObjectUniforms[MaxObjects];
    // GPU skinning: joint palette matrices of all skinned objects of the current frame (uploaded to ViewState.SkinBuf)
    Matrix4x4[] _skinMats;
    int _skinCursor;
    // GPU morph targets: morph delta vec4s for all skinned models of the current frame (uploaded to ViewState.MorphBuf)
    const int MorphBufVec4s = 262144; // 4 MB
    readonly Vector4[] _morphData = new Vector4[MorphBufVec4s];
    int _morphCursor;
    readonly Dictionary<string, (int baseIndex, int targets, int verts)> _morphRegions = new();
    readonly List<Transform> _boneScratch = new();
    public bool Initialized { get; private set; }
    public int TempBindGroupCount => _tempBgs.Count;
    /// <summary>Number of skinned sub-mesh draws collected by the last RenderView call (for automated tests / stats).</summary>
    public int LastSkinnedDrawItems { get; private set; }

    struct DrawItem
    {
        public MeshGpu Mesh; public MaterialGpu Material; public int ObjectIndex; public float Distance; public Vector3 Center; public float Radius; public bool CastShadows;
        public GameObject GameObject;
        public int IndexStart, IndexCount;
        public bool Skinned;
        // R5: instancing (1 = single draw, 0 = collapsed into an earlier instanced base draw, >1 = base of an instance group)
        public int InstanceCount;
        // R5: indirect draw slot (>= 0) in the per-view indirect args buffer; -1 = direct draw
        public int IndirectSlot;
    }

    // ================================================================== init
    public void Init()
    {
        if (Initialized) return;
        GpuSamplers.Init();
        var VF = ShaderStage.Vertex | ShaderStage.Fragment;
        var F = ShaderStage.Fragment;
        var C = ShaderStage.Compute;

        LFrame = GpuFactory.CreateBindGroupLayout("LFrame", (0, VF, BglKind.Uniform), (1, VF, BglKind.StorageRO), (2, VF, BglKind.StorageRO), (3, VF, BglKind.StorageRO),
            (4, VF, BglKind.Texture2D), (5, VF, BglKind.SamplerFiltering));
        LFrameOnly = GpuFactory.CreateBindGroupLayout("LFrameOnly", (0, VF, BglKind.Uniform));
        LFrameSky = GpuFactory.CreateBindGroupLayout("LFrameSky", (0, VF, BglKind.Uniform), (1, F, BglKind.Texture2D), (2, F, BglKind.SamplerFiltering));
        LCluster = GpuFactory.CreateBindGroupLayout("LCluster", (0, C, BglKind.Uniform), (1, C, BglKind.StorageRO), (2, C, BglKind.StorageRW), (3, C, BglKind.StorageRW));
        // Material bind group is visible to Fragment and Vertex: Shader Graph vertex stages can read exposed properties & textures.

        LMaterial = GpuFactory.CreateBindGroupLayout("LMaterial", (0, VF, BglKind.Uniform), (1, VF, BglKind.Texture2D), (2, VF, BglKind.Texture2D), (3, VF, BglKind.Texture2D), (4, VF, BglKind.SamplerFiltering), (5, VF, BglKind.Texture2D));
        LObjectDyn = GpuFactory.CreateBindGroupLayout("LObjectDyn", (0, ShaderStage.Vertex | ShaderStage.Fragment, BglKind.UniformDynamic));
        LShadowFrameDyn = GpuFactory.CreateBindGroupLayout("LShadowFrameDyn", (0, ShaderStage.Vertex, BglKind.UniformDynamic));
        LShadowTex = GpuFactory.CreateBindGroupLayout("LShadowTex", (0, F, BglKind.TextureDepth2D), (1, F, BglKind.TextureDepth2D), (2, F, BglKind.TextureDepth2D), (3, F, BglKind.TextureDepth2D), (4, F, BglKind.SamplerComparison),
            (5, F, BglKind.TextureDepth2D), (6, F, BglKind.TextureDepth2D), (7, F, BglKind.TextureDepth2D), (8, F, BglKind.TextureDepth2D),
            (9, ShaderStage.Vertex, BglKind.StorageRO), (10, ShaderStage.Vertex, BglKind.StorageRO),
            (11, F, BglKind.Texture2D), (12, F, BglKind.Texture2D), (13, F, BglKind.SamplerFiltering),
            (14, ShaderStage.Vertex, BglKind.StorageRO));
        LSsao = GpuFactory.CreateBindGroupLayout("LSsao", (0, F, BglKind.Uniform), (1, F, BglKind.TextureDepth2D), (2, F, BglKind.Uniform));
        LSsaoBlur = GpuFactory.CreateBindGroupLayout("LSsaoBlur", (0, F, BglKind.Uniform), (1, F, BglKind.Texture2D));
        LSsaoApply = GpuFactory.CreateBindGroupLayout("LSsaoApply", (0, F, BglKind.Texture2D), (1, F, BglKind.Texture2D), (2, F, BglKind.SamplerFiltering));
        LBloom = GpuFactory.CreateBindGroupLayout("LBloom", (0, F, BglKind.SamplerFiltering), (1, F, BglKind.Texture2D), (2, F, BglKind.Uniform));
        LTonemap = GpuFactory.CreateBindGroupLayout("LTonemap", (0, F, BglKind.Uniform), (1, F, BglKind.Texture2D), (2, F, BglKind.Texture2D), (3, F, BglKind.SamplerFiltering), (4, F, BglKind.Texture2D), (5, F, BglKind.StorageRO));
        LFxaa = GpuFactory.CreateBindGroupLayout("LFxaa", (0, F, BglKind.Uniform), (1, F, BglKind.Texture2D), (2, F, BglKind.SamplerFiltering));
        LTaa = GpuFactory.CreateBindGroupLayout("LTaa", (0, F, BglKind.Uniform), (1, F, BglKind.Texture2D), (2, F, BglKind.Texture2D), (3, F, BglKind.TextureDepth2D), (4, F, BglKind.SamplerFiltering), (5, F, BglKind.Uniform));
        LSsr = GpuFactory.CreateBindGroupLayout("LSsr", (0, F, BglKind.Uniform), (1, F, BglKind.Texture2D), (2, F, BglKind.TextureDepth2D), (3, F, BglKind.SamplerFiltering), (4, F, BglKind.Uniform));
        LExpHist = GpuFactory.CreateBindGroupLayout("LExpHist", (0, C, BglKind.Uniform), (1, C, BglKind.Texture2D), (2, C, BglKind.StorageRW));
        LExpAdapt = GpuFactory.CreateBindGroupLayout("LExpAdapt", (0, C, BglKind.Uniform), (1, C, BglKind.StorageRO), (2, C, BglKind.StorageRW));
        LHiZDepth = GpuFactory.CreateBindGroupLayout("LHiZDepth", (0, C, BglKind.Uniform), (1, C, BglKind.TextureDepth2D), (2, C, BglKind.StorageTexture2D));
        LHiZDown = GpuFactory.CreateBindGroupLayout("LHiZDown", (0, C, BglKind.Texture2D), (1, C, BglKind.StorageTexture2D));
        LHiZOccl = GpuFactory.CreateBindGroupLayout("LHiZOccl", (0, C, BglKind.Uniform), (1, C, BglKind.StorageRO), (2, C, BglKind.StorageRW),
            (3, C, BglKind.Texture2D), (4, C, BglKind.Texture2D), (5, C, BglKind.Texture2D), (6, C, BglKind.Texture2D), (7, C, BglKind.Texture2D), (8, C, BglKind.StorageRW));
        // GPU skinning joint palette (vertex-stage storage buffer, bound as group 4 in PBR shaders and group 2 in depth-only shaders)
        LSkin = GpuFactory.CreateBindGroupLayout("LSkin", (0, ShaderStage.Vertex, BglKind.StorageRO), (1, ShaderStage.Vertex, BglKind.StorageRO), (2, ShaderStage.Vertex, BglKind.StorageRO));

        // WebGPU guarantees 4 bind groups: PBR shaders carry the skin palette in group 3 (binding 9, next to the shadow textures)
        PL_Pbr = GpuFactory.CreatePipelineLayout(LFrame.Handle, LMaterial.Handle, LObjectDyn.Handle, LShadowTex.Handle);
        PL_Shadow = GpuFactory.CreatePipelineLayout(LShadowFrameDyn.Handle, LObjectDyn.Handle, LSkin.Handle);
        PL_Cluster = GpuFactory.CreatePipelineLayout(LCluster.Handle);
        PL_Skybox = GpuFactory.CreatePipelineLayout(LFrameSky.Handle);
        PL_Grid = GpuFactory.CreatePipelineLayout(LFrameOnly.Handle);
        PL_Depth = GpuFactory.CreatePipelineLayout(LFrameOnly.Handle, LObjectDyn.Handle, LSkin.Handle);
        // Shader Graph geometry passes also see the material bind group (vertex stage properties / textures + cutout alpha)
        PL_GraphShadow = GpuFactory.CreatePipelineLayout(LShadowFrameDyn.Handle, LMaterial.Handle, LObjectDyn.Handle, LSkin.Handle);
        PL_GraphDepth = GpuFactory.CreatePipelineLayout(LFrameOnly.Handle, LMaterial.Handle, LObjectDyn.Handle, LSkin.Handle);
        PL_Ssao = GpuFactory.CreatePipelineLayout(LSsao.Handle);
        PL_SsaoBlur = GpuFactory.CreatePipelineLayout(LSsaoBlur.Handle);
        PL_SsaoApply = GpuFactory.CreatePipelineLayout(LSsaoApply.Handle);
        PL_Bloom = GpuFactory.CreatePipelineLayout(LBloom.Handle);
        PL_Tonemap = GpuFactory.CreatePipelineLayout(LTonemap.Handle);
        PL_Fxaa = GpuFactory.CreatePipelineLayout(LFxaa.Handle);
        PL_Taa = GpuFactory.CreatePipelineLayout(LTaa.Handle);
        PL_Ssr = GpuFactory.CreatePipelineLayout(LSsr.Handle);
        PL_ExpHist = GpuFactory.CreatePipelineLayout(LExpHist.Handle);
        PL_ExpAdapt = GpuFactory.CreatePipelineLayout(LExpAdapt.Handle);
        PL_HiZDepth = GpuFactory.CreatePipelineLayout(LHiZDepth.Handle);
        PL_HiZDown = GpuFactory.CreatePipelineLayout(LHiZDown.Handle);
        PL_HiZOccl = GpuFactory.CreatePipelineLayout(LHiZOccl.Handle);
        LOutline = GpuFactory.CreateBindGroupLayout("LOutline", (0, F, BglKind.Uniform), (1, F, BglKind.Texture2D), (2, F, BglKind.Texture2D), (3, F, BglKind.SamplerFiltering));
        PL_Outline = GpuFactory.CreatePipelineLayout(LOutline.Handle);

        // R5 compact GPU vertex layout: 36 bytes / vertex (was 80 bytes): pos f32x3, normal snorm8x4, tangent snorm8x4,
        // uv f32x2, joints uint8x4, weights unorm8x4. CPU MeshData / .mesh artifacts keep the 80-byte Vertex struct.
        _meshLayout = GpuUtil.MakeVertexLayout(GpuVertexStride, (0, VertexFormat.Float32x3, 0), (1, VertexFormat.Snorm8x4, 12), (2, VertexFormat.Snorm8x4, 16), (3, VertexFormat.Float32x2, 20), (4, VertexFormat.Uint8x4, 28), (5, VertexFormat.Unorm8x4, 32));
        var meshVbs = new[] { _meshLayout };

        var std = ShaderLibrary.Get("Standard");
        _pbrOpaque = GpuFactory.CreateRasterPipeline("PBR Opaque", std.Module, "vs_main", "fs_main", PL_Pbr, meshVbs, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.None, CullMode.Back, depthWrite: true, depthTest: true, depthCompare: CompareFunction.LessEqual);
        _pbrTransparent = GpuFactory.CreateRasterPipeline("PBR Transparent", std.Module, "vs_main", "fs_main", PL_Pbr, meshVbs, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.Alpha, CullMode.Back, depthWrite: false, depthTest: true, depthCompare: CompareFunction.Less);
        _pbrOpaqueDS = GpuFactory.CreateRasterPipeline("PBR Opaque Double Sided", std.Module, "vs_main", "fs_main", PL_Pbr, meshVbs, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.None, CullMode.None, depthWrite: true, depthTest: true, depthCompare: CompareFunction.LessEqual);
        _pbrTransparentDS = GpuFactory.CreateRasterPipeline("PBR Transparent Double Sided", std.Module, "vs_main", "fs_main", PL_Pbr, meshVbs, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.Alpha, CullMode.None, depthWrite: false, depthTest: true, depthCompare: CompareFunction.Less);

        var shadow = ShaderLibrary.Get("Shadow");
        _shadowDepth = GpuFactory.CreateRasterPipeline("Shadow Depth", shadow.Module, "vs_main", "", PL_Shadow, meshVbs, Array.Empty<TextureFormat>(), TextureFormat.Depth32float,
            cull: CullMode.Back, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less);
        _shadowDepthDS = GpuFactory.CreateRasterPipeline("Shadow Depth Double Sided", shadow.Module, "vs_main", "", PL_Shadow, meshVbs, Array.Empty<TextureFormat>(), TextureFormat.Depth32float,
            cull: CullMode.None, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less);

        var pointShadow = ShaderLibrary.Get("PointShadow");
        _pointShadow = GpuFactory.CreateRasterPipeline("Point Shadow", pointShadow.Module, "vs_main", "fs_main", PL_Shadow, meshVbs, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.None, CullMode.Back, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less);
        _pointShadowDS = GpuFactory.CreateRasterPipeline("Point Shadow Double Sided", pointShadow.Module, "vs_main", "fs_main", PL_Shadow, meshVbs, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.None, CullMode.None, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less);

        var depthOnly = ShaderLibrary.Get("DepthOnly");
        // small positive bias pushes the prepass depth slightly away so ForwardOpaque (LessEqual) never loses fragments to
        // FMA contraction differences between the DepthOnly and Standard vertex shaders
        _depthPipe = GpuFactory.CreateRasterPipeline("Depth Prepass", depthOnly.Module, "vs_main", "", PL_Depth, meshVbs, Array.Empty<TextureFormat>(), TextureFormat.Depth32float,
            cull: CullMode.Back, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less, depthBias: true, biasSlope: 2.0f, biasConst: 6);

        var sky = ShaderLibrary.Get("Skybox");
        _skybox = GpuFactory.CreateRasterPipeline("Skybox", sky.Module, "vs_main", "fs_main", PL_Skybox, null, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.None, CullMode.None, depthWrite: false, depthTest: true, depthCompare: CompareFunction.LessEqual);

        var grid = ShaderLibrary.Get("Grid");
        _grid = GpuFactory.CreateRasterPipeline("Grid", grid.Module, "vs_main", "fs_main", PL_Grid, null, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.Premultiplied, CullMode.None, depthWrite: false, depthTest: true, depthCompare: CompareFunction.LessEqual);

        var ssao = ShaderLibrary.Get("SSAO");
        _ssao = GpuFactory.CreateRasterPipeline("SSAO", ssao.Module, "vs_main", "fs_main", PL_Ssao, null, new[] { TextureFormat.R8Unorm }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);
        var ssaoBlur = ShaderLibrary.Get("SSAOBlur");
        _ssaoBlur = GpuFactory.CreateRasterPipeline("SSAO Blur", ssaoBlur.Module, "vs_main", "fs_main", PL_SsaoBlur, null, new[] { TextureFormat.R8Unorm }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);

        var ssaoApply = ShaderLibrary.Get("SSAOApply");
        _ssaoApply = GpuFactory.CreateRasterPipeline("SSAO Apply", ssaoApply.Module, "vs_main", "fs_main", PL_SsaoApply, null, new[] { TextureFormat.Rgba16float }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);

        var bloomDown = ShaderLibrary.Get("BloomDown");
        _bloomPrefilter = GpuFactory.CreateRasterPipeline("Bloom Prefilter", bloomDown.Module, "vs_main", "fs_prefilter", PL_Bloom, null, new[] { TextureFormat.Rgba16float }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);
        _bloomDown = GpuFactory.CreateRasterPipeline("Bloom Down", bloomDown.Module, "vs_main", "fs_down", PL_Bloom, null, new[] { TextureFormat.Rgba16float }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);
        var bloomUp = ShaderLibrary.Get("BloomUp");
        _bloomUp = GpuFactory.CreateRasterPipeline("Bloom Up", bloomUp.Module, "vs_main", "fs_up", PL_Bloom, null, new[] { TextureFormat.Rgba16float }, null, BlendKind.Additive, CullMode.None, depthWrite: false, depthTest: false);

        var tonemap = ShaderLibrary.Get("Tonemap");
        _tonemap = GpuFactory.CreateRasterPipeline("Tonemap", tonemap.Module, "vs_main", "fs_main", PL_Tonemap, null, new[] { TextureFormat.Rgba8UnormSrgb }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);
        var fxaa = ShaderLibrary.Get("Fxaa");
        _fxaa = GpuFactory.CreateRasterPipeline("FXAA", fxaa.Module, "vs_main", "fs_main", PL_Fxaa, null, new[] { TextureFormat.Rgba8UnormSrgb }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);
        var taaShader = ShaderLibrary.Get("Taa");
        _taa = GpuFactory.CreateRasterPipeline("TAA", taaShader.Module, "vs_main", "fs_main", PL_Taa, null, new[] { TextureFormat.Rgba16float }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);
        var ssrShader = ShaderLibrary.Get("Ssr");
        _ssr = GpuFactory.CreateRasterPipeline("SSR", ssrShader.Module, "vs_main", "fs_main", PL_Ssr, null, new[] { TextureFormat.Rgba16float }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);
        var expHist = ShaderLibrary.Get("AutoExposure");
        _expHistPipe = GpuFactory.CreateComputePipeline("Auto Exposure Histogram", expHist.Module, "cs_hist", PL_ExpHist);
        var expAdapt = ShaderLibrary.Get("AutoExposureAdapt");
        _expAdaptPipe = GpuFactory.CreateComputePipeline("Auto Exposure Adapt", expAdapt.Module, "cs_adapt", PL_ExpAdapt);
        var hizDepth = ShaderLibrary.Get("HiZDepth");
        _hizDepthPipe = GpuFactory.CreateComputePipeline("HiZ Depth Base", hizDepth.Module, "cs_depth", PL_HiZDepth);
        var hizDown = ShaderLibrary.Get("HiZDown");
        _hizDownPipe = GpuFactory.CreateComputePipeline("HiZ Downsample", hizDown.Module, "cs_down", PL_HiZDown);
        var hizOccl = ShaderLibrary.Get("HiZOcclusion");
        _hizOcclPipe = GpuFactory.CreateComputePipeline("HiZ Occlusion Test", hizOccl.Module, "cs_main", PL_HiZOccl);
        var selMask = ShaderLibrary.Get("SelectionMask");
        // note: the mask is intentionally rendered without depth testing — comparing two separately compiled shaders' depth
        // outputs for the same mesh is not bit-exact (FMA contraction) and produces speckled holes in the mask.
        _selMask = GpuFactory.CreateRasterPipeline("Selection Mask", selMask.Module, "vs_main", "fs_main", PL_Depth, new[] { _meshLayout }, new[] { TextureFormat.R8Unorm }, null, BlendKind.None, CullMode.Back, depthWrite: false, depthTest: false);
        var selOutline = ShaderLibrary.Get("SelectionOutline");
        _outline = GpuFactory.CreateRasterPipeline("Selection Outline", selOutline.Module, "vs_main", "fs_main", PL_Outline, null, new[] { TextureFormat.Rgba8UnormSrgb }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);

        var cluster = ShaderLibrary.Get("Cluster");
        _clusterPipe = GpuFactory.CreateComputePipeline("Cluster Build", cluster.Module, "cs_main", PL_Cluster);

        // default textures
        _whiteR8 = new GpuTexture(1, 1, TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, "WhiteLinear");
        _whiteR8.Upload(new byte[] { 255, 255, 255, 255 });
        _whiteSrgb = new GpuTexture(1, 1, TextureFormat.Rgba8UnormSrgb, TextureUsage.TextureBinding | TextureUsage.CopyDst, "White");
        _whiteSrgb.Upload(new byte[] { 255, 255, 255, 255 });
        _blackSrgb = new GpuTexture(1, 1, TextureFormat.Rgba8UnormSrgb, TextureUsage.TextureBinding | TextureUsage.CopyDst, "Black");
        _blackSrgb.Upload(new byte[] { 0, 0, 0, 255 });
        _flatNormal = new GpuTexture(1, 1, TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, "FlatNormal");
        _flatNormal.Upload(new byte[] { 128, 128, 255, 255 });
        _whiteOrm = new GpuTexture(1, 1, TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, "WhiteOrm");
        _whiteOrm.Upload(new byte[] { 255, 255, 255, 255 });
        _dummyDepth = new GpuTexture(1, 1, TextureFormat.Depth32float, TextureUsage.RenderAttachment | TextureUsage.TextureBinding, "DummyDepth");
        _dummyEnv = new GpuTexture(1, 1, TextureFormat.Rgba16float, TextureUsage.TextureBinding | TextureUsage.CopyDst, "DummyEnv");
        {
            var px = new byte[8];
            EnvironmentMapData.WriteHalf(px, 0, 0f); EnvironmentMapData.WriteHalf(px, 2, 0f); EnvironmentMapData.WriteHalf(px, 4, 0f); EnvironmentMapData.WriteHalf(px, 6, 1f);
            _dummyEnv.UploadRaw(px, 0, 1, 1, 8);
        }
        _dummyPointShadow = new GpuTexture(1, 1, TextureFormat.Rgba16float, TextureUsage.TextureBinding | TextureUsage.CopyDst, "DummyPointShadow");
        {
            var px = new byte[8];
            EnvironmentMapData.WriteHalf(px, 0, 1f); EnvironmentMapData.WriteHalf(px, 2, 1f); EnvironmentMapData.WriteHalf(px, 4, 1f); EnvironmentMapData.WriteHalf(px, 6, 1f);
            _dummyPointShadow.UploadRaw(px, 0, 1, 1, 8);
        }
        _dummyLut = new GpuTexture(1, 1, TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, "DummyLut");
        _dummyLut.Upload(new byte[] { 0, 0, 0, 255 });

        for (int i = 0; i < _views.Length; i++) InitViewState(_views[i]);
        InitR6();
        _defaultMaterial = CreateMaterial(null, "");
        Initialized = true;
    }

    void InitViewState(ViewState v)
    {
        v.FrameUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 1280, "FrameUbo");
        v.LightsBuf = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, (ulong)(MaxLights * 64), "Lights");
        v.CountsBuf = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, (ulong)(ClusterCount * 4), "ClusterCounts");
        v.IndicesBuf = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, (ulong)(ClusterCount * MaxLightsPerCluster * 4), "ClusterIndices");
        v.ObjectUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, (ulong)(MaxObjects * ObjectStride), "Objects");
        v.ObjectStore = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst, (ulong)(MaxObjects * ObjectStride), "ObjectStore");
        v.ShadowUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 4 * 256, "ShadowUbo");
        v.LocalShadowUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 4 * 256, "LocalShadowUbo");
        v.PointShadowUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 12 * 256, "PointShadowUbo");
        v.ParamsUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 8 * 256, "ParamsUbo");
        v.OutlineUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 16, "OutlineUbo");
        v.SkinBuf = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, (ulong)(MaxObjects * MaxJointsPerSkin * 64), "SkinPalette");
        v.MorphBuf = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, (ulong)(MorphBufVec4s * 16), "MorphDeltas");
        v.ExpPartial = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, 32 * 18 * 64 * 4, "ExpPartial");
        v.ExpState = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, 16, "ExpState");
        v.ExpState.Write(new float[] { 1f, 0f, 0f, 0f });
        v.ExpParamUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 64, "ExpParams");
        v.IndirectArgs = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.Indirect | BufferUsage.CopySrc, (ulong)(MaxObjects * 20), "IndirectArgs");
        v.DrawInfoBuf = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst, (ulong)(MaxObjects * 16), "DrawInfo");
        v.OcclusionCounter = GpuUtil.CreateBuffer(BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, 16, "OcclusionCounter");
        v.DecalUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 16 * 256, "DecalUbo");
        v.ParticleUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 16 * 256, "ParticleUbo");

        v.ClusterComputeBg = new BindGroupBuilder().Buffer(0, v.FrameUbo).Buffer(1, v.LightsBuf).Buffer(2, v.CountsBuf).Buffer(3, v.IndicesBuf).Build(LCluster.Handle, "ClusterCompute");
        v.FrameBgPbr = new BindGroupBuilder().Buffer(0, v.FrameUbo).Buffer(1, v.LightsBuf).Buffer(2, v.CountsBuf).Buffer(3, v.IndicesBuf).Texture(4, _dummyEnv).Sampler(5, GpuSamplers.LinearClamp).Build(LFrame.Handle, "FramePbr");
        v.FrameBgSingle = new BindGroupBuilder().Buffer(0, v.FrameUbo).Build(LFrameOnly.Handle, "FrameSingle");
        v.FrameBgSky = new BindGroupBuilder().Buffer(0, v.FrameUbo).Texture(1, _dummyEnv).Sampler(2, GpuSamplers.LinearClamp).Build(LFrameSky.Handle, "FrameSky");
        v.EnvTexBound = _dummyEnv;
        v.PointShadowFrameBg = new BindGroupBuilder().Buffer(0, v.PointShadowUbo, 0, 256).Build(LShadowFrameDyn.Handle, "PointShadowFrame");
        v.ObjectBg = new BindGroupBuilder().Buffer(0, v.ObjectUbo, 0, ObjectStride).Build(LObjectDyn.Handle, "ObjectDyn");
        v.ShadowFrameBg = new BindGroupBuilder().Buffer(0, v.ShadowUbo, 0, 256).Build(LShadowFrameDyn.Handle, "ShadowFrame");
        v.LocalShadowFrameBg = new BindGroupBuilder().Buffer(0, v.LocalShadowUbo, 0, 256).Build(LShadowFrameDyn.Handle, "LocalShadowFrame");
        v.SkinBg = new BindGroupBuilder().Buffer(0, v.SkinBuf).Buffer(1, v.MorphBuf).Buffer(2, v.ObjectStore).Build(LSkin.Handle, "SkinPalette");
    }

    // ================================================================== caches

    MeshGpu GetMesh(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        if (_meshes.TryGetValue(guid, out var m)) return m.Valid ? m : null;
        var data = AssetDatabase.LoadMesh(guid);
        if (data == null) { _meshes[guid] = new MeshGpu(); return null; }
        var gpu = CreateMeshGpu(data);
        _meshes[guid] = gpu;
        return gpu.Valid ? gpu : null;
    }

    static byte QuantSnorm(float v)
    {
        int q = (int)MathF.Round(Math.Clamp(v, -1f, 1f) * 127f);
        return (byte)(sbyte)Math.Clamp(q, -127, 127);
    }

    /// <summary>Packs the 80-byte CPU vertex into the 36-byte GPU layout (quantized normals/tangents/joints/weights).</summary>
    static byte[] PackVertices(Vertex[] verts)
    {
        var buf = new byte[verts.Length * GpuVertexStride];
        for (int i = 0; i < verts.Length; i++)
        {
            ref readonly var v = ref verts[i];
            int o = i * GpuVertexStride;
            BitConverter.TryWriteBytes(buf.AsSpan(o + 0), v.Position.x);
            BitConverter.TryWriteBytes(buf.AsSpan(o + 4), v.Position.y);
            BitConverter.TryWriteBytes(buf.AsSpan(o + 8), v.Position.z);
            buf[o + 12] = QuantSnorm(v.Normal.x); buf[o + 13] = QuantSnorm(v.Normal.y); buf[o + 14] = QuantSnorm(v.Normal.z); buf[o + 15] = 0;
            buf[o + 16] = QuantSnorm(v.Tangent.x); buf[o + 17] = QuantSnorm(v.Tangent.y); buf[o + 18] = QuantSnorm(v.Tangent.z); buf[o + 19] = QuantSnorm(v.Tangent.w >= 0f ? 1f : -1f);
            BitConverter.TryWriteBytes(buf.AsSpan(o + 20), v.UV.x);
            BitConverter.TryWriteBytes(buf.AsSpan(o + 24), v.UV.y);
            // joints: uint8x4 (palette limit 128 joints)
            buf[o + 28] = (byte)Math.Clamp((int)MathF.Round(v.Joints.x), 0, 255);
            buf[o + 29] = (byte)Math.Clamp((int)MathF.Round(v.Joints.y), 0, 255);
            buf[o + 30] = (byte)Math.Clamp((int)MathF.Round(v.Joints.z), 0, 255);
            buf[o + 31] = (byte)Math.Clamp((int)MathF.Round(v.Joints.w), 0, 255);
            // weights: unorm8x4
            buf[o + 32] = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(v.Weights.x, 0f, 1f) * 255f), 0, 255);
            buf[o + 33] = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(v.Weights.y, 0f, 1f) * 255f), 0, 255);
            buf[o + 34] = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(v.Weights.z, 0f, 1f) * 255f), 0, 255);
            buf[o + 35] = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(v.Weights.w, 0f, 1f) * 255f), 0, 255);
        }
        return buf;
    }

    MeshGpu CreateMeshGpu(MeshData data)
    {
        var gpu = new MeshGpu { Bounds = data.Bounds, VertexCount = data.Vertices.Length };
        gpu.VertexBytes = (ulong)Math.Max(1, data.Vertices.Length) * GpuVertexStride;
        gpu.Vb = GpuUtil.CreateBuffer(BufferUsage.Vertex | BufferUsage.CopyDst, gpu.VertexBytes, "MeshVB");
        if (data.Vertices.Length > 0) gpu.Vb.Write(PackVertices(data.Vertices));
        gpu.Ib = GpuUtil.CreateBuffer(BufferUsage.Index | BufferUsage.CopyDst, (ulong)Math.Max(4, data.Indices.Length * 4), "MeshIB");
        if (data.Indices.Length > 0) gpu.Ib.Write(data.Indices);
        gpu.IndexCount = (uint)data.Indices.Length;
        gpu.Valid = gpu.IndexCount > 0;
        return gpu;
    }

    /// <summary>Uploads (and caches) the merged skinned mesh of an imported glTF model asset.</summary>
    MeshGpu GetModelMesh(string modelGuid, ModelAsset model)
    {
        if (string.IsNullOrEmpty(modelGuid) || model?.Mesh == null) return null;
        string key = "model:" + modelGuid;
        if (_modelMeshes.TryGetValue(key, out var m)) return m.Valid ? m : null;
        var gpu = model.Mesh.Vertices.Length > 0 ? CreateMeshGpu(model.Mesh) : new MeshGpu();
        _modelMeshes[key] = gpu;
        return gpu.Valid ? gpu : null;
    }

    /// <summary>Maps an importer storage format to the WebGPU texture format (sRGB variant for colour textures).</summary>
    public static TextureFormat GpuFormatOf(TexFormat f, bool srgb) => f switch
    {
        TexFormat.BC1 => srgb ? TextureFormat.BC1RgbaUnormSrgb : TextureFormat.BC1RgbaUnorm,
        TexFormat.BC3 => srgb ? TextureFormat.BC3RgbaUnormSrgb : TextureFormat.BC3RgbaUnorm,
        TexFormat.BC4 => TextureFormat.BC4RUnorm,
        TexFormat.BC5 => TextureFormat.BC5RGUnorm,
        _ => srgb ? TextureFormat.Rgba8UnormSrgb : TextureFormat.Rgba8Unorm,
    };

    /// <summary>First texture referenced by the material (Standard albedo/normal/orm or the graph's first assigned Texture2D property).</summary>
    static string MaterialSamplerTexture(MaterialData data, ShaderGraphData graph)
    {
        if (graph != null)
        {
            foreach (var p in graph.Properties)
                if (p.IsTexture && data.Textures.TryGetValue(p.Name, out var g) && !string.IsNullOrEmpty(g) && AssetDatabase.GetEntry(g) != null) return g;
            return "";
        }
        return !string.IsNullOrEmpty(data.AlbedoMap) ? data.AlbedoMap
            : (!string.IsNullOrEmpty(data.NormalMap) ? data.NormalMap
            : (!string.IsNullOrEmpty(data.OrmMap) ? data.OrmMap : data.EmissiveMap));
    }

    /// <summary>Sampler chosen from the import settings of the material's first assigned texture map (wrap / filter / anisotropy).</summary>
    static string MaterialSamplerKey(MaterialData data, ShaderGraphData graph)
    {
        string guid = MaterialSamplerTexture(data, graph);
        if (string.IsNullOrEmpty(guid) || AssetDatabase.GetEntry(guid) == null) return GpuSamplers.KeyOf(TextureWrapMode.Repeat, TextureFilterMode.Trilinear, 4);
        var s = AssetDatabase.GetTextureSettings(guid);
        return GpuSamplers.KeyOf(s.Wrap, s.Filter, s.AnisoLevel);
    }

    static Sampler* MaterialSampler(MaterialData data, ShaderGraphData graph)
    {
        string guid = MaterialSamplerTexture(data, graph);
        if (string.IsNullOrEmpty(guid) || AssetDatabase.GetEntry(guid) == null) return GpuSamplers.LinearRepeat;
        var s = AssetDatabase.GetTextureSettings(guid);
        return GpuSamplers.Get(s.Wrap, s.Filter, s.AnisoLevel);
    }

    GpuTexture GetTexture(string guid, GpuTexture fallback, bool srgb)
    {
        if (string.IsNullOrEmpty(guid)) return fallback;
        if (_textures.TryGetValue(guid, out var t)) return t ?? fallback;
        // imported texture artifact: mip chain + optional BC block compression + sRGB mode resolved by the importer
        var art = AssetDatabase.LoadTexArtifact(guid);
        if (art != null && art.MipCount > 0 && art.Mips.Length == art.MipCount && art.Mips[0] != null)
        {
            var fmt = GpuFormatOf(art.Format, art.Srgb);
            var tex = new GpuTexture(art.Width, art.Height, fmt, TextureUsage.TextureBinding | TextureUsage.CopyDst, "Tex:" + guid, art.MipCount);
            int block = GpuTexture.BlockBytes(fmt);
            tex.Name = art.Width + "x" + art.Height + " " + art.FormatLabel;
            for (int m = 0; m < art.MipCount; m++)
            {
                if (block > 0) tex.UploadCompressed(art.Mips[m], m, art.MipW[m], art.MipH[m], block);
                else tex.Upload(art.Mips[m], m, 0, art.MipW[m], art.MipH[m]);
            }
            _textures[guid] = tex;
            return tex;
        }
        // legacy fallback (non-PNG / missing artifact): raw RGBA8 upload from the source file
        var data = AssetDatabase.LoadTexture(guid);
        if (data == null) { _textures[guid] = null; return fallback; }
        var legacy = new GpuTexture(data.Width, data.Height, srgb ? TextureFormat.Rgba8UnormSrgb : TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, data.Name);
        legacy.Upload(data.Rgba);
        _textures[guid] = legacy;
        return legacy;
    }

    /// <summary>Drops GPU resources that depend on an asset: called after re-import / import-settings changes.</summary>
    public void InvalidateAsset(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return;
        if (_textures.TryGetValue(guid, out var tex)) { tex?.Dispose(); _textures.Remove(guid); }
        if (_meshes.TryGetValue(guid, out var mesh))
        {
            mesh?.Vb?.Dispose(); mesh?.Ib?.Dispose();
            _meshes.Remove(guid);
        }
        string modelKey = "model:" + guid;
        if (_modelMeshes.TryGetValue(modelKey, out var mmesh))
        {
            mmesh?.Vb?.Dispose(); mmesh?.Ib?.Dispose();
            _modelMeshes.Remove(modelKey);
        }
        // a saved Shader Graph drops its compiled module + pipeline variants so the next frame recompiles it
        if (_graphShaders.TryGetValue(guid, out var gs)) { ReleaseGraphShader(gs); _graphShaders.Remove(guid); }
        if (_envs.TryGetValue(guid, out var envGpu)) { envGpu.Tex?.Dispose(); _envs.Remove(guid); }
        // materials may reference the changed texture / mesh / shader — rebuild their uniform buffers and bind groups next frame
        foreach (var mg in _materials.Values)
        {
            mg.Ubo?.Dispose(); mg.Ubo = null;
            if (mg.Bg != null) { Gpu.Api.BindGroupRelease(mg.Bg); mg.Bg = null; }
            mg.AlbedoTex = mg.NormalTex = mg.OrmTex = mg.EmissiveTex = null;
            mg.Graph = null;
            mg.Hash = "";
        }
    }

    MaterialGpu GetMaterial(string guid)
    {
        var data = AssetDatabase.LoadMaterial(guid);
        if (data == null) return _defaultMaterial;
        return GetOrCreateMaterial(data, guid);
    }

    MaterialGpu CreateMaterial(MaterialData data, string guid)
    {
        data ??= new MaterialData { Name = "Default-Material", AlbedoColor = new Color(0.72f, 0.72f, 0.74f, 1f), Smoothness = 0.35f };
        return GetOrCreateMaterial(data, guid ?? "__default");
    }

    MaterialGpu GetOrCreateMaterial(MaterialData data, string cacheKey)
    {
        string mode = data.RenderingMode ?? "Opaque";
        GraphShaderGpu graph = null;
        string keywordKey = "";
        if (!data.IsStandardShader)
        {
            if (data.Keywords.Count > 0)
            {
                var gdef = AssetDatabase.LoadShaderGraph(data.Shader);
                if (gdef != null)
                {
                    var active = gdef.Keywords.Where(k => data.Keywords.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
                    keywordKey = string.Join(",", active);
                }
            }
            graph = GetGraphShader(data.Shader, keywordKey);
            if (graph == null || !graph.Ready) graph = null;   // compile failure falls back to the built-in Standard shader
        }
        var graphData = graph?.Graph;
        var sampler = MaterialSampler(data, graphData);
        string samplerKey = MaterialSamplerKey(data, graphData);
        string graphKey = graph != null ? GraphMaterialKey(graph, data) : "";
        string hash = $"{data.AlbedoColor}|{data.Metallic}|{data.Smoothness}|{data.EmissionColor}|{data.EmissionIntensity}|{data.NormalScale}|{data.OcclusionStrength}|{data.Tiling}|{data.Offset}|{data.AlbedoMap}|{data.NormalMap}|{data.OrmMap}|{data.EmissiveMap}|{data.AlphaCutoff}|{mode}|{data.DoubleSided}|{samplerKey}|{data.Shader}|{keywordKey}|{graphKey}";
        if (_materials.TryGetValue(cacheKey, out var existing) && existing.Hash == hash && existing.Bg != null) return existing;
        MaterialGpu mg = existing ?? new MaterialGpu();
        var graphCfg = graph != null ? BuildGraphConfig(graph.Graph, data) : default;
        mg.Hash = hash;
        mg.Cfg = graphCfg;
        mg.Transparent = mode == "Transparent" || (graph != null && graphCfg.ForcedTransparent);
        mg.DoubleSided = data.DoubleSided;
        mg.Graph = graph;
        mg.Ubo ??= GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 512, "MaterialUbo");
        float cutoff = mode == "Cutout" ? Mathf.Clamp(data.AlphaCutoff, 0.001f, 0.999f) : 0f;
        mg.StandardCutout = graph == null && cutoff > 0f;
        var mu = new MaterialUniforms
        {
            BaseColor = new Vector4(data.AlbedoColor.linearRgb, data.AlbedoColor.a),
            Emission = new Vector4(data.EmissionColor.linearRgb, data.EmissionIntensity),
            Pbr = new Vector4(data.Metallic, Mathf.Clamp01(1f - data.Smoothness), data.NormalScale, data.OcclusionStrength),
            UvParams = new Vector4(data.Tiling.x, data.Tiling.y, data.Offset.x, data.Offset.y),
            Flags = new Vector4(string.IsNullOrEmpty(data.NormalMap) ? 0 : 1, string.IsNullOrEmpty(data.OrmMap) ? 0 : 1, cutoff, data.DoubleSided ? 1 : 0)
        };
        mg.Ubo.WriteStruct(mu);
        if (graph != null)
        {
            WriteGraphUniforms(mg, graph, data);
            AssignGraphTextures(mg, graph, data);
        }
        else
        {
            mg.AlbedoTex = GetTexture(data.AlbedoMap, _whiteSrgb, true);
            mg.NormalTex = GetTexture(data.NormalMap, _flatNormal, false);
            mg.OrmTex = GetTexture(data.OrmMap, _whiteOrm, false);
            mg.EmissiveTex = GetTexture(data.EmissiveMap, _whiteSrgb, true);
        }
        if (mg.Bg != null) { Gpu.Api.BindGroupRelease(mg.Bg); mg.Bg = null; }
        mg.Bg = new BindGroupBuilder().Buffer(0, mg.Ubo).Texture(1, mg.AlbedoTex).Texture(2, mg.NormalTex).Texture(3, mg.OrmTex).Sampler(4, sampler).Texture(5, mg.EmissiveTex).Build(LMaterial.Handle, "Material");
        _materials[cacheKey] = mg;
        return mg;
    }

    void ReleaseTempBindGroups()
    {
        foreach (var bg in _tempBgs) if (bg != IntPtr.Zero) Gpu.Api.BindGroupRelease((BindGroup*)bg);
        _tempBgs.Clear();
    }

    /// <summary>Loads (and caches) a Radiance .hdr environment map as an RGBA16F equirect texture with a CPU mip chain + SH9 irradiance.</summary>
    EnvGpu GetEnvironment(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        if (_envs.TryGetValue(guid, out var cached)) return cached;
        var e = new EnvGpu();
        var entry = AssetDatabase.GetEntry(guid);
        if (entry == null || !File.Exists(entry.FullPath)) { e.Error = "environment asset missing"; _envs[guid] = e; return e; }
        try
        {
            var data = EnvironmentMapData.Build(HdrImage.Load(entry.FullPath));
            if (data == null) { e.Error = "invalid .hdr image"; _envs[guid] = e; return e; }
            FillEnvGpu(e, data);
            Debug.Log($"Environment '{entry.Name}' loaded: {data.Width}x{data.Height}, {data.MipCount} mip levels, max luminance {data.MaxLuminance:F1}");
        }
        catch (Exception ex) { e.Error = ex.Message; Debug.LogError($"Environment '{entry?.Name}' failed to load: {ex.Message}"); }
        _envs[guid] = e;
        return e;
    }

    /// <summary>Uploads a CPU environment map (mip chain + SH9) into GPU textures / SH vectors.</summary>
    void FillEnvGpu(EnvGpu e, EnvironmentMapData data)
    {
        var tex = new GpuTexture(data.Width, data.Height, TextureFormat.Rgba16float, TextureUsage.TextureBinding | TextureUsage.CopyDst, "Env:" + data.Width + "x" + data.Height, data.MipCount);
        for (int m = 0; m < data.MipCount; m++) tex.UploadRaw(data.MipRgba16F[m], m, data.MipW[m], data.MipH[m], 8);
        e.Tex = tex; e.Mips = data.MipCount;
        for (int k = 0; k < 9; k++) e.ShV[k] = new Vector4(data.Sh[k * 3], data.Sh[k * 3 + 1], data.Sh[k * 3 + 2], 0f);
    }

    static float Halton(int index, int b)
    {
        float f = 1f, r = 0f;
        int i = index;
        while (i > 0) { f /= b; r += f * (i % b); i /= b; }
        return r;
    }

    /// <summary>Loads and caches an Adobe/Resolve .cube 3D LUT stored as a 2D strip (width = N*N, height = N).</summary>
    LutGpu GetLut(string guid)
    {
        if (string.IsNullOrEmpty(guid)) return null;
        if (_luts.TryGetValue(guid, out var cached)) return cached;
        var e = new LutGpu();
        var entry = AssetDatabase.GetEntry(guid);
        if (entry == null || !File.Exists(entry.FullPath)) { e.Error = "LUT asset missing"; _luts[guid] = e; return e; }
        try
        {
            int n = 0;
            var vals = new List<float>(3 * 32 * 32 * 32);
            foreach (var raw in File.ReadLines(entry.FullPath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2) n = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                    continue;
                }
                if (char.IsLetter(line[0])) continue; // TITLE / DOMAIN_MIN / DOMAIN_MAX
                var tok = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (tok.Length < 3) continue;
                if (!float.TryParse(tok[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r)) continue;
                float.TryParse(tok[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float g);
                float.TryParse(tok[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float b);
                vals.Add(r); vals.Add(g); vals.Add(b);
            }
            if (n < 2 || n > 64 || vals.Count < n * n * n * 3) { e.Error = $"invalid .cube LUT (size {n}, {vals.Count / 3} entries)"; _luts[guid] = e; return e; }
            int count = n * n * n;
            var bytes = new byte[count * 4];
            for (int i = 0; i < count; i++)
            {
                bytes[i * 4 + 0] = (byte)Math.Clamp((int)MathF.Round(vals[i * 3 + 0] * 255f), 0, 255);
                bytes[i * 4 + 1] = (byte)Math.Clamp((int)MathF.Round(vals[i * 3 + 1] * 255f), 0, 255);
                bytes[i * 4 + 2] = (byte)Math.Clamp((int)MathF.Round(vals[i * 3 + 2] * 255f), 0, 255);
                bytes[i * 4 + 3] = 255;
            }
            var tex = new GpuTexture(n * n, n, TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, "LUT:" + entry.Name);
            tex.Upload(bytes);
            e.Tex = tex; e.Size = n;
            Debug.Log($"LUT '{entry.Name}' loaded: {n}^3");
        }
        catch (Exception ex) { e.Error = ex.Message; Debug.LogError($"LUT '{entry?.Name}' failed to load: {ex.Message}"); }
        _luts[guid] = e;
        return e;
    }

    /// <summary>Rebuilds the per-view frame bind groups that carry the HDRI environment texture when it changes.</summary>
    void BindFrameEnvironment(ViewState view, GpuTexture envTex)
    {
        if (view.EnvTexBound == envTex) return;
        if (view.FrameBgPbr != null) Gpu.Api.BindGroupRelease(view.FrameBgPbr);
        if (view.FrameBgSky != null) Gpu.Api.BindGroupRelease(view.FrameBgSky);
        view.FrameBgPbr = new BindGroupBuilder().Buffer(0, view.FrameUbo).Buffer(1, view.LightsBuf).Buffer(2, view.CountsBuf).Buffer(3, view.IndicesBuf)
            .Texture(4, envTex).Sampler(5, GpuSamplers.LinearClamp).Build(LFrame.Handle, "FramePbr");
        view.FrameBgSky = new BindGroupBuilder().Buffer(0, view.FrameUbo).Texture(1, envTex).Sampler(2, GpuSamplers.LinearClamp).Build(LFrameSky.Handle, "FrameSky");
        view.EnvTexBound = envTex;
    }

    // ================================================================== render
    public RenderResult RenderView(RenderViewId viewId, Camera camera, Scene scene, int width, int height, RenderSettings settings, float time)
    {
        if (!Initialized) Init();
        width = Math.Max(8, width); height = Math.Max(8, height);
        ReleaseTempBindGroups();
        int vIdx = (int)viewId;
        if (_lastW[vIdx] != width || _lastH[vIdx] != height)
        {
            bool hadSize = _lastW[vIdx] > 0;
            _lastW[vIdx] = width; _lastH[vIdx] = height;
            // target size changed (window resize): drop transient textures of the old size so the pool cannot grow unbounded
            if (hadSize) RenderGraph.TrimPool();
        }
        var view = _views[vIdx];
        var result = new RenderResult { Width = width, Height = height };
        EnvGpu envGpu = null;
        GpuTexture envTex = _dummyEnv;
        if (!string.IsNullOrEmpty(settings.EnvironmentGuid))
        {
            var cand = GetEnvironment(settings.EnvironmentGuid);
            if (cand?.Tex != null) { envGpu = cand; envTex = cand.Tex; }
        }
        BindFrameEnvironment(view, envTex);
        LutGpu lutGpu = null;
        if (!string.IsNullOrEmpty(settings.LutGuid))
        {
            var cand = GetLut(settings.LutGuid);
            if (cand?.Tex != null) lutGpu = cand;
        }

        // ---------------------------------------------------------------- collect
        Vector3 camPos = camera.Position, camFwd = camera.Forward, camRight = camera.Right, camUp = camera.Up;
        Matrix4x4 viewMat = camera.ViewMatrix;
        float aspect = (float)width / height;
        Matrix4x4 projMat = camera.GetProjectionMatrix(aspect);
        bool taaOn = settings.Taa;
        if (taaOn)
        {
            // sub-pixel Halton(2,3) jitter; temporal accumulation resolves it into anti-aliasing
            float jx = Halton(view.TaaFrames + 1, 2) - 0.5f, jy = Halton(view.TaaFrames + 1, 3) - 0.5f;
            projMat.m8 -= jx * 2f / width;
            projMat.m9 -= jy * 2f / height;
        }
        Matrix4x4 viewProj = projMat * viewMat;
        Matrix4x4 invViewProj = viewProj.Inverse();
        var frustum = Frustum.FromViewProj(viewProj);

        var opaque = new List<DrawItem>();
        var transparent = new List<DrawItem>();
        int objCount = 0, culled = 0, skinnedDraws = 0;
        _skinCursor = 0;
        _morphCursor = 0;
        _morphRegions.Clear();

        foreach (var mr in scene.FindComponents<MeshRenderer>())
        {
            if (!mr.Enabled || !mr.GameObject.ActiveInHierarchy) continue;
            int layer = mr.GameObject.Layer;
            if (layer >= 0 && layer < 32 && (settings.VisibleLayers & (1u << layer)) == 0) continue;   // layer hidden in this view
            // Unity semantics: a disabled (or missing) Mesh Filter means the object has no geometry to draw
            var mf = mr.GameObject.GetComponent<MeshFilter>();
            if (mf == null || !mf.Enabled) continue;
            string meshGuid = mf.MeshGuid, matGuid = mr.MaterialGuid;
            // R5 LOD group: projected screen height (bounding sphere) selects the detail level
            var lodGroup = mr.GameObject.GetComponent<LODGroup>();
            if (lodGroup != null && lodGroup.Enabled && lodGroup.Levels != null && lodGroup.Levels.Count > 0)
            {
                var baseMesh = GetMesh(lodGroup.Levels[0].MeshGuid) ?? GetMesh(mf.MeshGuid);
                if (baseMesh == null) continue;
                Matrix4x4 w0 = mr.Transform.LocalToWorldMatrix;
                Vector3 c0 = w0.MultiplyPoint3x4(baseMesh.Bounds.center);
                Vector3 sc0 = mr.Transform.LossyScale;
                float rad0 = baseMesh.Bounds.extents.magnitude * MathF.Max(MathF.Abs(sc0.x), MathF.Max(MathF.Abs(sc0.y), MathF.Abs(sc0.z)));
                float zView = MathF.Max(Vector3.Dot(c0 - camPos, camFwd), 0.001f);
                float screenH = camera.Orthographic ? rad0 * projMat.m5 : rad0 * projMat.m5 / zView;
                int lodIdx = lodGroup.SelectLod(screenH);
                lodGroup.ApplySelection(lodIdx, screenH);
                if (lodIdx >= 0 && lodIdx < lodGroup.Levels.Count && !string.IsNullOrEmpty(lodGroup.Levels[lodIdx].MeshGuid)) meshGuid = lodGroup.Levels[lodIdx].MeshGuid;
                if (!string.IsNullOrEmpty(lodGroup.MaterialGuid)) matGuid = lodGroup.MaterialGuid;
            }
            var mesh = GetMesh(meshGuid);
            if (mesh == null) mesh = GetMesh(mf.MeshGuid);
            if (mesh == null) continue;
            Matrix4x4 world = mr.Transform.LocalToWorldMatrix;
            Vector3 center = world.MultiplyPoint3x4(mesh.Bounds.center);
            Vector3 sc = mr.Transform.LossyScale;
            float maxScale = MathF.Max(MathF.Abs(sc.x), MathF.Max(MathF.Abs(sc.y), MathF.Abs(sc.z)));
            float radius = mesh.Bounds.extents.magnitude * maxScale;
            if (!frustum.TestSphere(center, radius)) { culled++; continue; }
            if (objCount >= MaxObjects) continue;
            var mat = GetMaterial(matGuid);
            Matrix4x4 nm = world.Inverse().Transposed();
            nm.m3 = 0; nm.m7 = 0; nm.m11 = 0; nm.m15 = 1;
            _objectData[objCount] = new ObjectUniforms { Model = world, NormalMatrix = nm, Tint = new Vector4(mr.Tint.r, mr.Tint.g, mr.Tint.b, mr.Tint.a) };
            var item = new DrawItem { Mesh = mesh, Material = mat, ObjectIndex = objCount, Center = center, Radius = radius, CastShadows = mr.CastShadows, GameObject = mr.GameObject, IndexStart = 0, IndexCount = (int)mesh.IndexCount, InstanceCount = 1, IndirectSlot = -1 };
            item.Distance = Vector3.Dot(center - camPos, camFwd);
            if (mat.Transparent) transparent.Add(item); else opaque.Add(item);
            objCount++;
        }

        // ---- skinned models (glTF): joint palettes + one draw item per material sub-mesh sharing the model's palette
        foreach (var smr in scene.FindComponents<SkinnedMeshRenderer>())
        {
            if (!smr.Enabled || !smr.GameObject.ActiveInHierarchy) continue;
            int layer = smr.GameObject.Layer;
            if (layer >= 0 && layer < 32 && (settings.VisibleLayers & (1u << layer)) == 0) continue;
            var model = AssetDatabase.LoadModel(smr.ModelGuid);
            if (model == null) continue;
            var mesh = GetModelMesh(smr.ModelGuid, model);
            if (mesh == null) continue;
            Matrix4x4 world = smr.Transform.LocalToWorldMatrix;
            Vector3 center = world.MultiplyPoint3x4(mesh.Bounds.center);
            Vector3 sc = smr.Transform.LossyScale;
            float maxScale = MathF.Max(MathF.Abs(sc.x), MathF.Max(MathF.Abs(sc.y), MathF.Abs(sc.z)));
            // inflated radius: animated limbs can swing outside the bind-pose bounds
            float radius = mesh.Bounds.extents.magnitude * maxScale * 1.35f + 0.25f;
            if (!frustum.TestSphere(center, radius)) { culled++; continue; }

            int paletteCount = Mathf.Clamp(model.PaletteCount, 1, MaxJointsPerSkin);
            _skinMats ??= new Matrix4x4[MaxObjects * MaxJointsPerSkin];
            int skinBase = _skinCursor;
            if (skinBase + paletteCount > MaxObjects * MaxJointsPerSkin) continue;
            for (int i = 0; i < paletteCount; i++) _skinMats[skinBase + i] = Matrix4x4.identity;
            var skelRoot = smr.Transform.Find("Skeleton");
            if (skelRoot != null && model.Bones.Count > 0)
            {
                _boneScratch.Clear();
                CollectBones(skelRoot, _boneScratch);
                if (_boneScratch.Count == model.Bones.Count)
                {
                    Matrix4x4 invRenderer = smr.Transform.WorldToLocalMatrix;
                    for (int b = 0; b < model.Bones.Count; b++)
                    {
                        var bone = model.Bones[b];
                        if (bone.BindIndex < 0 || bone.BindIndex >= paletteCount) continue;
                        Matrix4x4 jointRel = invRenderer * _boneScratch[b].LocalToWorldMatrix;
                        _skinMats[skinBase + bone.BindIndex] = jointRel * bone.InverseBind;
                    }
                }
            }
            _skinCursor += paletteCount;

            Matrix4x4 nm = world.Inverse().Transposed();
            nm.m3 = 0; nm.m7 = 0; nm.m11 = 0; nm.m15 = 1;
            Color tint = smr.Tint;
            var matGuids = smr.MaterialGuids;

            // ---- morph targets: upload this model's position/normal deltas once per frame into the shared morph buffer
            int morphBase = 0, morphTargets = 0, morphVerts = 0;
            int totalMorph = model.Mesh.MorphTargets.Count;
            if (totalMorph > 0 && model.Mesh.Vertices.Length > 0)
            {
                morphVerts = model.Mesh.Vertices.Length;
                int tc = Math.Min(8, totalMorph);
                string mkey = smr.ModelGuid ?? "";
                if (_morphRegions.TryGetValue(mkey, out var reg))
                {
                    morphBase = reg.baseIndex; morphTargets = reg.targets; morphVerts = reg.verts;
                }
                else
                {
                    int need = tc * morphVerts * 2;
                    if (_morphCursor + need <= MorphBufVec4s)
                    {
                        morphBase = _morphCursor; _morphCursor += need; morphTargets = tc;
                        for (int k = 0; k < tc; k++)
                        {
                            var mt = model.Mesh.MorphTargets[k];
                            int o = morphBase + k * morphVerts * 2;
                            var pd = mt.PositionDeltas; var nd = mt.NormalDeltas;
                            for (int vi = 0; vi < morphVerts; vi++)
                            {
                                Vector3 p = pd != null && vi < pd.Length ? pd[vi] : Vector3.zero;
                                Vector3 n = nd != null && vi < nd.Length ? nd[vi] : Vector3.zero;
                                _morphData[o + vi] = new Vector4(p.x, p.y, p.z, 0f);
                                _morphData[o + morphVerts + vi] = new Vector4(n.x, n.y, n.z, 0f);
                            }
                        }
                    }
                    _morphRegions[mkey] = (morphBase, morphTargets, morphVerts);
                }
            }
            Vector4 mw0 = Vector4.zero, mw1 = Vector4.zero;
            var morphWeights = smr.MorphWeights;
            if (morphTargets > 0 && morphWeights != null)
            {
                mw0 = new Vector4(morphWeights.Length > 0 ? morphWeights[0] : 0f, morphWeights.Length > 1 ? morphWeights[1] : 0f, morphWeights.Length > 2 ? morphWeights[2] : 0f, morphWeights.Length > 3 ? morphWeights[3] : 0f);
                mw1 = new Vector4(morphWeights.Length > 4 ? morphWeights[4] : 0f, morphWeights.Length > 5 ? morphWeights[5] : 0f, morphWeights.Length > 6 ? morphWeights[6] : 0f, morphWeights.Length > 7 ? morphWeights[7] : 0f);
            }

            int subCount = model.Mesh.SubMeshes.Count;
            int loopCount = subCount > 0 ? subCount : 1;
            for (int si = 0; si < loopCount; si++)
            {
                if (objCount >= MaxObjects) break;
                int istart = 0, icount = (int)mesh.IndexCount;
                MaterialGpu mat;
                if (subCount > 0)
                {
                    var sub = model.Mesh.SubMeshes[si];
                    istart = sub.IndexStart; icount = sub.IndexCount;
                    string overrideGuid = matGuids != null && si < matGuids.Length ? matGuids[si] : "";
                    if (!string.IsNullOrEmpty(overrideGuid) && AssetDatabase.GetEntry(overrideGuid) != null)
                        mat = GetMaterial(overrideGuid);
                    else if (model.Materials.Count > 0)
                        mat = GetOrCreateMaterial(model.Materials[Mathf.Clamp(sub.MaterialIndex, 0, model.Materials.Count - 1)], "model:" + smr.ModelGuid + ":" + sub.MaterialIndex);
                    else mat = _defaultMaterial;
                }
                else mat = _defaultMaterial;
                if (icount <= 0) continue;
                _objectData[objCount] = new ObjectUniforms
                {
                    Model = world, NormalMatrix = nm, Tint = new Vector4(tint.r, tint.g, tint.b, tint.a),
                    P0 = new Vector4(skinBase, 1f, 0f, 0f),
                    P1 = new Vector4(morphBase, morphTargets, morphVerts, 0f),
                    P2 = mw0, P3 = mw1,
                };
                var item = new DrawItem { Mesh = mesh, Material = mat, ObjectIndex = objCount, Center = center, Radius = radius, CastShadows = smr.CastShadows, GameObject = smr.GameObject, IndexStart = istart, IndexCount = icount, Skinned = true, InstanceCount = 1, IndirectSlot = -1 };
                item.Distance = Vector3.Dot(center - camPos, camFwd);
                if (mat.Transparent) transparent.Add(item); else opaque.Add(item);
                objCount++;
                skinnedDraws++;
            }
        }
        LastSkinnedDrawItems = skinnedDraws;

        transparent.Sort((a, b) => b.Distance.CompareTo(a.Distance));
        result.VisibleObjects = opaque.Count + transparent.Count;
        result.CulledObjects = culled;

        // ---- R5 automatic GPU instancing: group identical static Standard opaque draws (mesh + material + tint + cast flags).
        // Group instances get contiguous ObjectUniforms slots; the base draw carries p4=(base, 1) and instance_index selects per-instance data.
        if (settings.Instancing && opaque.Count > 1)
        {
            var groups = new Dictionary<(MeshGpu, MaterialGpu, float, float, float, float, bool), List<DrawItem>>();
            var singles = new List<DrawItem>();
            foreach (var it in opaque)
            {
                if (it.Skinned || it.Material.Graph != null) { singles.Add(it); continue; }
                var tint = _objectData[it.ObjectIndex].Tint;
                var key = (it.Mesh, it.Material, tint.x, tint.y, tint.z, tint.w, it.CastShadows);
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<DrawItem>();
                list.Add(it);
            }
            var newObjects = new ObjectUniforms[objCount];
            int write = 0;
            var newOpaque = new List<DrawItem>(opaque.Count);
            foreach (var kv in groups)
            {
                var list = kv.Value;
                if (list.Count < 2) { foreach (var it in list) singles.Add(it); continue; }
                int baseIdx = write;
                for (int k = 0; k < list.Count; k++)
                {
                    var it = list[k];
                    var src = _objectData[it.ObjectIndex];
                    newObjects[write] = src;
                    it.ObjectIndex = write;
                    if (k == 0)
                    {
                        it.InstanceCount = list.Count;
                        var o = src; o.P4 = new Vector4(baseIdx, 1f, 0f, 0f);
                        newObjects[write] = o;
                    }
                    else it.InstanceCount = 0;
                    write++;
                    newOpaque.Add(it);
                }
                result.InstancedGroups++;
                result.SavedDrawCalls += list.Count - 1;
            }
            foreach (var it in singles)
            {
                var it2 = it;
                newObjects[write] = _objectData[it2.ObjectIndex];
                it2.ObjectIndex = write++;
                newOpaque.Add(it2);
            }
            for (int ti = 0; ti < transparent.Count; ti++)
            {
                var it = transparent[ti];
                newObjects[write] = _objectData[it.ObjectIndex];
                it.ObjectIndex = write++;
                transparent[ti] = it;
            }
            Array.Copy(newObjects, _objectData, write);
            opaque.Clear(); opaque.AddRange(newOpaque);
            objCount = write;
        }

        // ---- R5 indirect draw slots for static Standard opaque draws + bounding spheres for Hi-Z occlusion
        int indirectSlots = 0;
        bool depthPrepass = settings.HiZOcclusion && opaque.Count > 0;
        if (depthPrepass)
        {
            for (int oi = 0; oi < opaque.Count; oi++)
            {
                var it = opaque[oi];
                if (it.InstanceCount == 0 || it.Skinned || it.Material.Graph != null) continue;
                it.IndirectSlot = indirectSlots;
                opaque[oi] = it;
                Vector3 bc = it.Center;
                float br = it.Radius;
                if (it.InstanceCount > 1)
                {
                    for (int k = 1; k < it.InstanceCount && oi + k < opaque.Count; k++)
                    {
                        var mem = opaque[oi + k];
                        float dist = (mem.Center - bc).magnitude + mem.Radius;
                        if (dist > br) br = dist;
                    }
                }
                _drawInfos[indirectSlots] = new Vector4(bc.x, bc.y, bc.z, br);
                _indirectArgs[indirectSlots] = new DrawIndexedIndirectArgs
                {
                    indexCount = (uint)Math.Max(0, it.IndexCount),
                    instanceCount = (uint)Math.Max(1, it.InstanceCount),
                    firstIndex = (uint)Math.Max(0, it.IndexStart),
                    baseVertex = 0,
                    firstInstance = 0
                };
                indirectSlots++;
            }
        }
        result.OcclusionTested = indirectSlots;

        // ---------------------------------------------------------------- lights
        var lightComponents = new List<Light>();
        foreach (var l in scene.FindComponents<Light>()) if (l.Enabled && l.GameObject.ActiveInHierarchy) lightComponents.Add(l);
        Light sun = null;
        int lightCount = 0;
        int localShadowCount = 0;
        var localShadowLights = new Light[4];
        var localShadowVP = new Matrix4x4[4];
        int pointShadowCount = 0;
        var pointShadowLights = new Light[2];
        var pointShadowVP = new Matrix4x4[2, 6];
        foreach (var l in lightComponents)
        {
            if (lightCount >= MaxLights) break;
            Vector3 lp = l.Transform.Position, ld = l.Transform.Forward.normalized;
            Vector3 lin = l.Color.linearRgb;
            float shadowSlot = -1f;
            if (l.Type == LightType.Spot && l.CastShadows && settings.Shadows && localShadowCount < 4)
            {
                shadowSlot = localShadowCount;
                localShadowLights[localShadowCount] = l;
                localShadowCount++;
            }
            else if (l.Type == LightType.Point && l.CastShadows && settings.Shadows && settings.PointShadows && pointShadowCount < 2)
            {
                // point lights store their cube shadow atlas slot in spotParams.w as well
                shadowSlot = pointShadowCount;
                pointShadowLights[pointShadowCount] = l;
                pointShadowCount++;
            }
            var data = new LightData
            {
                PosRange = new Vector4(lp.x, lp.y, lp.z, l.Range),
                ColorIntensity = new Vector4(lin.x, lin.y, lin.z, l.Intensity),
                DirType = new Vector4(ld.x, ld.y, ld.z, (float)(int)l.Type),
                SpotParams = new Vector4(MathF.Cos(l.InnerSpotAngle * 0.5f * Mathf.Deg2Rad), MathF.Cos(l.SpotAngle * 0.5f * Mathf.Deg2Rad), 0, shadowSlot)
            };
            if (l.Type == LightType.Directional)
            {
                if (sun == null || (l.CastShadows && !sun.CastShadows)) sun = l;
            }
            _lightData[lightCount++] = data;
        }
        for (int s = 0; s < localShadowCount; s++)
        {
            var l = localShadowLights[s];
            Vector3 lp = l.Transform.Position, ld = l.Transform.Forward.normalized;
            Vector3 up = Mathf.Abs(ld.y) > 0.98f ? Vector3.forward : Vector3.up;
            Matrix4x4 lv = Matrix4x4.LookAt(lp, lp + ld, up);
            Matrix4x4 lproj = Matrix4x4.Perspective(Mathf.Clamp(l.SpotAngle, 2f, 170f) * Mathf.Deg2Rad, 1f, 0.12f, MathF.Max(1f, l.Range) + 0.5f);
            localShadowVP[s] = lproj * lv;
            var su = new ShadowUniforms { LightViewProj = localShadowVP[s], Params = new Vector4(0, 0, time, 0) };
            view.LocalShadowUbo.WriteStruct(su, (ulong)(s * 256));
        }
        result.Lights = lightCount;
        result.PointShadowLights = pointShadowCount;
        LastPointShadowLights = pointShadowCount;
        // point light cube shadow faces: 6 x 90 degree cameras rendered into a 3x2 distance atlas per light
        if (pointShadowCount > 0)
        {
            Vector3[] faceDirs = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };
            Vector3[] faceUps = { new(0, 1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1), new(0, 1, 0), new(0, 1, 0) };
            for (int p = 0; p < pointShadowCount; p++)
            {
                Vector3 lp = pointShadowLights[p].Transform.Position;
                float lr = MathF.Max(1f, pointShadowLights[p].Range);
                Matrix4x4 lproj = Matrix4x4.Perspective(MathF.PI * 0.5f, 1f, 0.08f, lr + 0.5f);
                for (int f = 0; f < 6; f++)
                {
                    Matrix4x4 lv = Matrix4x4.LookAt(lp, lp + faceDirs[f], faceUps[f]);
                    pointShadowVP[p, f] = lproj * lv;
                    var su = new ShadowUniforms { LightViewProj = pointShadowVP[p, f], Params = new Vector4(0, 0, time, 0), Pad0 = new Vector4(lp.x, lp.y, lp.z, lr) };
                    view.PointShadowUbo.WriteStruct(su, (ulong)((p * 6 + f) * 256));
                }
            }
        }
        // make sure the shadow-casting sun is included even if we picked the first directional
        Vector3 sunToDir = sun != null ? -sun.Transform.Forward.normalized : new Vector3(0.3f, 0.8f, 0.4f).normalized;
        Vector3 sunLinear = sun != null ? sun.Color.linearRgb * sun.Intensity : new Vector3(0, 0, 0);

        // ---------------------------------------------------------------- shadow cascades
        int cascadeCount = settings.Shadows && sun != null && sun.CastShadows ? Mathf.Clamp(settings.CascadeCount, 1, 4) : 0;
        var cascadeVP = new Matrix4x4[4];
        var cascadeSplits = new float[4] { 0, 0, 0, 0 };
        var cascadeTexel = new float[4] { 0, 0, 0, 0 };
        float near = camera.NearClipPlane, shadowFar = MathF.Min(camera.FarClipPlane, MathF.Max(settings.ShadowDistance, camera.NearClipPlane + 1f));
        if (cascadeCount > 0)
        {
            float lambda = 0.72f;
            float[] splits = new float[5];
            splits[0] = near;
            for (int i = 1; i <= 4; i++)
            {
                float p = i / 4f;
                float logSplit = near * MathF.Pow(shadowFar / near, p);
                float linSplit = near + (shadowFar - near) * p;
                splits[i] = lambda * logSplit + (1f - lambda) * linSplit;
            }
            Matrix4x4 invView = viewMat.Inverse();
            float halfH = MathF.Tan(camera.FieldOfView * 0.5f * Mathf.Deg2Rad), halfW = halfH * aspect;
            Vector3 lightDir = sun.Transform.Forward.normalized;
            Vector3 up = MathF.Abs(lightDir.y) > 0.98f ? Vector3.forward : Vector3.up;
            for (int c = 0; c < 4; c++)
            {
                int ci = Mathf.Min(c, cascadeCount - 1);
                float zn = splits[ci], zf = splits[ci + 1];
                Vector3 mn = new(float.MaxValue), mx = new(float.MinValue);
                for (int k = 0; k < 8; k++)
                {
                    float d = (k & 4) == 0 ? zn : zf;
                    float vx = ((k & 1) == 0 ? -1f : 1f) * halfW * d;
                    float vy = ((k & 2) == 0 ? -1f : 1f) * halfH * d;
                    Vector3 w = invView.MultiplyPoint3x4(new Vector3(vx, vy, -d));
                    mn = Vector3.Min(mn, w); mx = Vector3.Max(mx, w);
                }
                Vector3 center = (mn + mx) * 0.5f;
                float radius = (mx - mn).magnitude * 0.5f;
                radius = MathF.Max(radius, 1f);
                // stabilize: snap radius to texel grid
                float texelWorld = radius * 2f / settings.ShadowResolution;
                Vector3 lightPos = center - lightDir * (radius + 4f);
                Matrix4x4 lView = Matrix4x4.LookAt(lightPos, center, up);
                Matrix4x4 lProj = Matrix4x4.Ortho(-radius, radius, -radius, radius, 0.05f, radius * 2f + 12f);
                cascadeVP[c] = lProj * lView;
                cascadeSplits[c] = splits[ci + 1];
                cascadeTexel[c] = texelWorld;
            }
        }
        else cascadeSplits[0] = camera.FarClipPlane;
        result.PassesExecuted = 0;

        // ---- R6: procedural sky graph environment (equirect capture -> SH9 + mips) when no .hdr environment is bound
        if (envGpu == null && !string.IsNullOrEmpty(settings.SkyGraphGuid))
        {
            var skyEnv = GetSkyEnvironment(settings.SkyGraphGuid, new Vector4(sunToDir.x, sunToDir.y, sunToDir.z, 1f),
                new Vector4(sunLinear.x, sunLinear.y, sunLinear.z, 1f), time);
            if (skyEnv?.Tex != null) { envGpu = skyEnv; envTex = skyEnv.Tex; }
        }
        BindFrameEnvironment(view, envTex);

        // ---------------------------------------------------------------- frame uniforms
        var frame = new FrameUniforms
        {
            ViewProj = viewProj, InvViewProj = invViewProj, View = viewMat, Proj = projMat,
            CameraPos = new Vector4(camPos.x, camPos.y, camPos.z, time),
            CameraFwd = new Vector4(camFwd.x, camFwd.y, camFwd.z, near),
            SunDir = new Vector4(sunToDir.x, sunToDir.y, sunToDir.z, sun != null ? 1f : 0f),
            SunColor = new Vector4(sunLinear.x, sunLinear.y, sunLinear.z, 1f),
            Ambient = new Vector4(settings.AmbientStrength, settings.AmbientStrength * 0.985f, settings.AmbientStrength * 0.955f, settings.FogDensity),
            ClusterParams = new Vector4(ClusterGridX, ClusterGridY, ClusterGridZ, MaxLightsPerCluster),
            ClusterParams2 = new Vector4(camera.FarClipPlane, lightCount, cascadeCount, 0),
            ScreenParams = new Vector4(width, height, 1f / width, 1f / height),
            Misc = new Vector4(time, cascadeCount > 0 ? 1f : 0f, settings.ShadowStrength, 0),
            CascadeSplits = new Vector4(cascadeSplits[0], cascadeSplits[1], cascadeSplits[2], cascadeSplits[3]),
            CameraRight = new Vector4(camRight.x, camRight.y, camRight.z, camera.FarClipPlane),
            CameraUp = new Vector4(camUp.x, camUp.y, camUp.z, camera.Orthographic ? 1f : 0f),
            Cascade0 = cascadeVP[0], Cascade1 = cascadeVP[1], Cascade2 = cascadeVP[2], Cascade3 = cascadeVP[3],
            CascadeTexel = new Vector4(cascadeTexel[0], cascadeTexel[1], cascadeTexel[2], cascadeTexel[3]),
            Pad = Vector4.zero,
            LocalShadow0 = localShadowVP[0], LocalShadow1 = localShadowVP[1], LocalShadow2 = localShadowVP[2], LocalShadow3 = localShadowVP[3],
            LocalShadowCount = new Vector4(localShadowCount, 0, 0, 0),
            EnvParams = new Vector4(settings.EnvironmentIntensity, settings.EnvironmentRotation * Mathf.Deg2Rad, envGpu != null ? 1f : 0f, envGpu != null ? envGpu.Mips - 1 : 0f),
            Sh0 = envGpu != null ? envGpu.ShV[0] : default, Sh1 = envGpu != null ? envGpu.ShV[1] : default, Sh2 = envGpu != null ? envGpu.ShV[2] : default,
            Sh3 = envGpu != null ? envGpu.ShV[3] : default, Sh4 = envGpu != null ? envGpu.ShV[4] : default, Sh5 = envGpu != null ? envGpu.ShV[5] : default,
            Sh6 = envGpu != null ? envGpu.ShV[6] : default, Sh7 = envGpu != null ? envGpu.ShV[7] : default, Sh8 = envGpu != null ? envGpu.ShV[8] : default,
            FogParams = new Vector4(settings.HeightFogDensity, settings.HeightFogBaseHeight, MathF.Max(settings.HeightFogFalloff, 0.001f), 0f),
            DebugParams = new Vector4(settings.DebugView, indirectSlots, 0f, 0f),
            PrevViewProj = view.HasPrevView ? view.PrevViewProj : viewProj
        };
        view.FrameUbo.WriteStruct(frame);
        view.LightsBuf.Write(_lightData, 0, lightCount);
        if (objCount > 0) { view.ObjectUbo.Write(_objectData, 0, objCount); view.ObjectStore.Write(_objectData, 0, objCount); }
        if (_skinCursor > 0 && _skinMats != null) view.SkinBuf.Write(_skinMats, 0, _skinCursor);
        if (_morphCursor > 0) view.MorphBuf.Write(_morphData, 0, _morphCursor);
        if (indirectSlots > 0)
        {
            view.DrawInfoBuf.Write(_drawInfos, 0, indirectSlots);
            view.IndirectArgs.Write(_indirectArgs, 0, indirectSlots);
        }
        view.OcclusionCounter.Write(new uint[] { 0u, 0u, 0u, 0u });

        // shadow UBO slots
        for (int c = 0; c < cascadeCount; c++)
        {
            var su = new ShadowUniforms { LightViewProj = cascadeVP[c], Params = new Vector4(1f / settings.ShadowResolution, cascadeTexel[c], time, 0) };
            view.ShadowUbo.WriteStruct(su, (ulong)(c * 256));
        }
        // param ubo slots (each 256 aligned)
        view.ParamsUbo.WriteStruct(new Vector4(settings.SsaoRadius, settings.SsaoIntensity, settings.SsaoBias, 0), 0);
        view.ParamsUbo.WriteStruct(new Vector4(1f / width, 1f / height, 0, 0), 256);
        view.ParamsUbo.WriteStruct(new Vector4(settings.BloomThreshold, settings.BloomKnee, 0, 0), 512);
        view.ParamsUbo.WriteStruct(new Vector4(0.5f, 1f, 0, 0), 768);   // bloom upsample weight (energy normalized)
        view.ParamsUbo.WriteStruct(new Vector4(settings.Exposure * camera.Exposure, settings.Bloom ? settings.BloomIntensity * 0.9f : 0f, settings.Contrast, settings.Saturation), 1024);
        view.ParamsUbo.WriteStruct(new Vector4(settings.Vignette, settings.Temperature, settings.TonemapMode, 0), 1040);
        view.ParamsUbo.WriteStruct(new Vector4(settings.LutIntensity, settings.AutoExposure ? 1f : 0f, lutGpu != null ? lutGpu.Size : 0f, settings.DebugView), 1056);
        view.ParamsUbo.WriteStruct(new Vector4(1f / width, 1f / height, 0, 0), 1280);
        bool taaReset = taaOn && (view.TaaFrames == 0 || view.TaaTex == null || view.TaaW != width || view.TaaH != height);
        view.ParamsUbo.WriteStruct(new Vector4(settings.TaaBlend, taaReset ? 1f : 0f, 0, 0), 1536);
        view.ParamsUbo.WriteStruct(new Vector4(settings.SsrIntensity, settings.SsrMaxDistance, settings.SsrSteps, settings.SsrThickness), 1792);
        // auto exposure compute params
        bool expReset = settings.AutoExposure && (view.ExpFrames == 0 || view.ExpW != width || view.ExpH != height);
        float expDt = Math.Clamp(time - view.LastExpTime, 0f, 0.1f);
        view.ExpParamUbo.WriteStruct(new Vector4(width, height, 1f / width, 1f / height), 0);
        view.ExpParamUbo.WriteStruct(new Vector4(settings.AutoExposureKey, settings.AutoExposureMin, settings.AutoExposureMax, settings.AutoExposureSpeed), 16);
        view.ExpParamUbo.WriteStruct(new Vector4(expDt, expReset ? 1f : 0f, 0f, 0f), 32);

        // ---- R6: decal projectors + GPU particle emitters
        var decals = new List<DecalRenderer>();
        foreach (var d in scene.FindComponents<DecalRenderer>()) if (d.Enabled && d.GameObject.ActiveInHierarchy && decals.Count < 16) decals.Add(d);
        var particleSystems = new List<ParticleSystem>();
        foreach (var p in scene.FindComponents<ParticleSystem>()) if (p.Enabled && p.GameObject.ActiveInHierarchy && particleSystems.Count < 16) particleSystems.Add(p);
        LastDecalCount = decals.Count;
        LastParticleSystems = particleSystems.Count;
        for (int di = 0; di < decals.Count; di++)
        {
            var d = decals[di];
            Matrix4x4 w = d.Transform.LocalToWorldMatrix;
            view.DecalUbo.WriteStruct(new DecalUniforms
            {
                World = w, WorldToLocal = w.Inverse(), Color = new Vector4(d.Color.r, d.Color.g, d.Color.b, d.Color.a * d.Opacity),
                Params = new Vector4(1f, d.EdgeFade, 0f, 0f)
            }, (ulong)(di * 256));
        }
        for (int pi = 0; pi < particleSystems.Count; pi++)
        {
            var ps = particleSystems[pi];
            Vector3 pos = ps.Transform.Position;
            view.ParticleUbo.WriteStruct(new ParticleUniforms
            {
                Origin = new Vector4(pos.x, pos.y, pos.z, 0f),
                Gravity = new Vector4(ps.Gravity.x, ps.Gravity.y, ps.Gravity.z, 0f),
                Emit = new Vector4(ps.Duration, ps.EmissionRate, ps.Lifetime, ps.Speed),
                SizeParams = new Vector4(ps.StartSize, ps.EndSize, ps.Spread, 0f),
                ColorStart = new Vector4(ps.StartColor.r, ps.StartColor.g, ps.StartColor.b, ps.StartColor.a),
                ColorEnd = new Vector4(ps.EndColor.r, ps.EndColor.g, ps.EndColor.b, ps.EndColor.a),
            }, (ulong)(pi * 256));
        }

        // ---------------------------------------------------------------- graph
        var graph = new RenderGraph(viewId == RenderViewId.SceneView ? "SceneView" : "GameView");
        int shadowRes = settings.ShadowResolution;
        var shadowH = new TextureHandle[4];
        for (int c = 0; c < 4; c++)
            shadowH[c] = graph.DeclareTexture(new TextureDesc { Name = $"Shadow{c}", Format = TextureFormat.Depth32float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding, Relative = false, Width = shadowRes, Height = shadowRes, Persistent = c < cascadeCount });

        var localShadowH = new TextureHandle[4];
        for (int s = 0; s < 4; s++)
            localShadowH[s] = graph.DeclareTexture(new TextureDesc { Name = $"LocalShadow{s}", Format = TextureFormat.Depth32float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding, Relative = false, Width = 1024, Height = 1024, Persistent = s < localShadowCount });

        // point light cube shadow atlases: 3x2 faces of linear distance (Rgba16float) + one shared transient depth buffer
        int pointRes = Mathf.Clamp(settings.PointShadowResolution, 128, 2048);
        var pointShadowH = new TextureHandle[2];
        for (int p = 0; p < 2; p++)
            pointShadowH[p] = graph.DeclareTexture(new TextureDesc { Name = $"PointShadow{p}", Format = TextureFormat.Rgba16float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding, Relative = false, Width = pointRes * 3, Height = pointRes * 2, Persistent = p < pointShadowCount });
        var pointDepthH = graph.DeclareTexture(new TextureDesc { Name = "PointShadowDepth", Format = TextureFormat.Depth32float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding, Relative = false, Width = pointRes * 3, Height = pointRes * 2 });

        var depthH = graph.DeclareTexture(new TextureDesc { Name = "Depth", Format = TextureFormat.Depth32float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding });
        var hdrH = graph.DeclareTexture(new TextureDesc { Name = "HDR", Format = TextureFormat.Rgba16float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding });
        var hdrApplyH = graph.DeclareTexture(new TextureDesc { Name = "HDR_AO", Format = TextureFormat.Rgba16float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding });
        var aoH = graph.DeclareTexture(new TextureDesc { Name = "SSAO", Format = TextureFormat.R8Unorm, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding });
        var aoBlurH = graph.DeclareTexture(new TextureDesc { Name = "SSAOBlur", Format = TextureFormat.R8Unorm, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding });
        var ldrH = graph.DeclareTexture(new TextureDesc { Name = "LDR", Format = TextureFormat.Rgba8UnormSrgb, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding, Persistent = true });
        var finalH = graph.DeclareTexture(new TextureDesc { Name = "Final", Format = TextureFormat.Rgba8UnormSrgb, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc, Persistent = true });

        // selection outline (Scene view): mask pass (all selected objects) + silhouette dilation composite
        var selMeshes = new List<(MeshGpu mesh, int objIndex, int indexStart, int indexCount, MaterialGpu mat)>();
        if (viewId == RenderViewId.SceneView)
        {
            var wanted = settings.SelectionObjects;
            if (wanted != null && wanted.Count > 0)
            {
                foreach (var it in opaque) if (it.GameObject != null && wanted.Contains(it.GameObject)) selMeshes.Add((it.Mesh, it.ObjectIndex, it.IndexStart, it.IndexCount, it.Material));
                foreach (var it in transparent) if (it.GameObject != null && wanted.Contains(it.GameObject)) selMeshes.Add((it.Mesh, it.ObjectIndex, it.IndexStart, it.IndexCount, it.Material));
            }
            else if (settings.SelectionObject != null)
            {
                foreach (var it in opaque) if (ReferenceEquals(it.GameObject, settings.SelectionObject)) selMeshes.Add((it.Mesh, it.ObjectIndex, it.IndexStart, it.IndexCount, it.Material));
                if (selMeshes.Count == 0)
                    foreach (var it in transparent) if (ReferenceEquals(it.GameObject, settings.SelectionObject)) selMeshes.Add((it.Mesh, it.ObjectIndex, it.IndexStart, it.IndexCount, it.Material));
            }
        }
        bool selOutline = selMeshes.Count > 0;
        var selMaskH = graph.DeclareTexture(new TextureDesc { Name = "SelMask", Format = TextureFormat.R8Unorm, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding });
        var outlineH = graph.DeclareTexture(new TextureDesc { Name = "FinalOutline", Format = TextureFormat.Rgba8UnormSrgb, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding, Persistent = selOutline });
        const int BloomLevels = 5;
        var bloomH = new TextureHandle[BloomLevels];
        for (int i = 0; i < BloomLevels; i++)
        {
            float s = 0.5f / (1 << i);
            bloomH[i] = graph.DeclareTexture(new TextureDesc { Name = $"Bloom{i}", Format = TextureFormat.Rgba16float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding, ScaleX = s, ScaleY = s });
        }
        bool shadowsOn = cascadeCount > 0;
        bool ssaoOn = settings.Ssao;
        bool bloomOn = settings.Bloom;
        Color clearCol = new(camera.ClearSkybox ? 0f : camera.Background.linearRgb.x, camera.ClearSkybox ? 0f : camera.Background.linearRgb.y, camera.ClearSkybox ? 0f : camera.Background.linearRgb.z, 1f);

        // ---- 1. cluster light culling (compute)
        {
            var b = graph.AddComputePass("ClusterLightCulling");
            b.AlwaysExecute = true;
            b.SetComputeFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.ComputePassEncoderSetPipeline(enc, _clusterPipe);
                Gpu.Api.ComputePassEncoderSetBindGroup(enc, 0, view.ClusterComputeBg, 0, null);
                Gpu.Api.ComputePassEncoderDispatchWorkgroups(enc, ClusterGridX / 4, (uint)((ClusterGridY + 3) / 4), ClusterGridZ / 4);
            });
        }

        // ---- 2. shadow cascades
        if (shadowsOn)
        {
            for (int c = 0; c < cascadeCount; c++)
            {
                int ci = c;
                var cascadeFrustum = Frustum.FromViewProj(cascadeVP[c]);
                var casters = new List<DrawItem>();
                foreach (var it in opaque)
                    if (it.InstanceCount != 0 && it.CastShadows && (it.InstanceCount > 1 || cascadeFrustum.TestSphere(it.Center, it.Radius))) casters.Add(it);
                var b = graph.AddRasterPass($"ShadowCascade{c}");
                b.SetDepthAttachment(shadowH[c], LoadOp.Clear, StoreOp.Store, 1f);
                b.SetRenderFunc(ctx =>
                {
                    var enc = ctx.Encoder;
                    uint frameOff = (uint)(ci * 256);
                    RenderPipeline* curPipe = _shadowDepth;
                    Gpu.Api.RenderPassEncoderSetPipeline(enc, curPipe);
                    foreach (var it in casters)
                    {
                        // graph materials with vertex displacement / cutout / custom culling use their own shadow shader
                        var gs = it.Material.Graph;
                        var mc = it.Material.Cfg;
                        RenderPipeline* graphPipe = gs != null && gs.Ready && mc.ForceGraphGeometry ? GetShadowPipeline(gs, mc.Cull, mc.Cutout) : null;
                        var wantPipe = graphPipe != null ? graphPipe : (it.Material.DoubleSided ? _shadowDepthDS : _shadowDepth);
                        if (wantPipe != curPipe) { Gpu.Api.RenderPassEncoderSetPipeline(enc, wantPipe); curPipe = wantPipe; }
                        SetBgDyn(enc, 0, view.ShadowFrameBg, frameOff);
                        if (graphPipe != null)
                        {
                            // PL_GraphShadow: 0 shadow frame, 1 material, 2 object, 3 skin/morph
                            SetBg(enc, 1, it.Material.Bg);
                            SetBgDyn(enc, 2, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                            SetBg(enc, 3, view.SkinBg);
                        }
                        else
                        {
                            SetBgDyn(enc, 1, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                            SetBg(enc, 2, view.SkinBg);
                        }
                        DrawMeshRange(enc, it.Mesh, it.IndexStart, it.IndexCount, it.InstanceCount);
                        result.DrawCalls++;
                    }
                });
            }
        }

        // ---- 2b. local light (spot) shadows
        for (int s = 0; s < localShadowCount; s++)
        {
            int si = s;
            var lf = Frustum.FromViewProj(localShadowVP[si]);
            var casters = new List<DrawItem>();
            foreach (var it in opaque)
                if (it.InstanceCount != 0 && it.CastShadows && (it.InstanceCount > 1 || lf.TestSphere(it.Center, it.Radius))) casters.Add(it);
            var b = graph.AddRasterPass($"SpotShadow{si}");
            b.SetDepthAttachment(localShadowH[si], LoadOp.Clear, StoreOp.Store, 1f);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                uint frameOff = (uint)(si * 256);
                RenderPipeline* curPipe = _shadowDepth;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, curPipe);
                foreach (var it in casters)
                {
                    var gs = it.Material.Graph;
                    var mc = it.Material.Cfg;
                    RenderPipeline* graphPipe = gs != null && gs.Ready && mc.ForceGraphGeometry ? GetShadowPipeline(gs, mc.Cull, mc.Cutout) : null;
                    var wantPipe = graphPipe != null ? graphPipe : (it.Material.DoubleSided ? _shadowDepthDS : _shadowDepth);
                    if (wantPipe != curPipe) { Gpu.Api.RenderPassEncoderSetPipeline(enc, wantPipe); curPipe = wantPipe; }
                    SetBgDyn(enc, 0, view.LocalShadowFrameBg, frameOff);
                    if (graphPipe != null)
                    {
                        SetBg(enc, 1, it.Material.Bg);
                        SetBgDyn(enc, 2, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                        SetBg(enc, 3, view.SkinBg);
                    }
                    else
                    {
                        SetBgDyn(enc, 1, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                        SetBg(enc, 2, view.SkinBg);
                    }
                    DrawMeshRange(enc, it.Mesh, it.IndexStart, it.IndexCount, it.InstanceCount);
                    result.DrawCalls++;
                }
            });
        }

        // ---- 2c. point light cube shadows (3x2 distance atlas per light, 6 faces via viewport / scissor)
        for (int p = 0; p < pointShadowCount; p++)
        {
            int pi = p;
            Vector3 lp = pointShadowLights[pi].Transform.Position;
            float lr = MathF.Max(1f, pointShadowLights[pi].Range);
            var casters = new List<DrawItem>();
            foreach (var it in opaque)
                if (it.InstanceCount != 0 && it.CastShadows && (it.InstanceCount > 1 || (it.Center - lp).magnitude <= lr + it.Radius + 0.5f)) casters.Add(it);
            var b = graph.AddRasterPass($"PointShadow{pi}");
            b.SetRenderAttachment(pointShadowH[pi], 0, LoadOp.Clear, StoreOp.Store, new Color(1, 1, 1, 1));
            b.SetDepthAttachment(pointDepthH, LoadOp.Clear, StoreOp.Store, 1f);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                float res = pointRes;
                RenderPipeline* curPipe = _pointShadow;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, curPipe);
                for (int f = 0; f < 6; f++)
                {
                    float vx = (f % 3) * res, vy = (f / 3) * res;
                    Gpu.Api.RenderPassEncoderSetViewport(enc, vx, vy, res, res, 0f, 1f);
                    Gpu.Api.RenderPassEncoderSetScissorRect(enc, (uint)vx, (uint)vy, (uint)res, (uint)res);
                    uint frameOff = (uint)((pi * 6 + f) * 256);
                    foreach (var it in casters)
                    {
                        var gs = it.Material.Graph;
                        var mc = it.Material.Cfg;
                        RenderPipeline* graphPipe = gs != null && gs.Ready && mc.ForceGraphGeometry ? GetPointShadowPipeline(gs, mc.Cull) : null;
                        var wantPipe = graphPipe != null ? graphPipe : (it.Material.DoubleSided ? _pointShadowDS : _pointShadow);
                        if (wantPipe != curPipe) { Gpu.Api.RenderPassEncoderSetPipeline(enc, wantPipe); curPipe = wantPipe; }
                        SetBgDyn(enc, 0, view.PointShadowFrameBg, frameOff);
                        if (graphPipe != null)
                        {
                            SetBg(enc, 1, it.Material.Bg);
                            SetBgDyn(enc, 2, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                            SetBg(enc, 3, view.SkinBg);
                        }
                        else
                        {
                            SetBgDyn(enc, 1, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                            SetBg(enc, 2, view.SkinBg);
                        }
                        DrawMeshRange(enc, it.Mesh, it.IndexStart, it.IndexCount, it.InstanceCount);
                        result.DrawCalls++;
                    }
                }
            });
        }

        // ---- 2d. depth prepass + Hi-Z pyramid + GPU occlusion test (feeds indirect draws in ForwardOpaque)
        const int HiZLevels = 5;
        var hizH = new TextureHandle[HiZLevels];
        if (depthPrepass)
        {
            var b = graph.AddRasterPass("DepthPrepass");
            b.SetDepthAttachment(depthH, LoadOp.Clear, StoreOp.Store, 1f);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                RenderPipeline* curPipe = null;
                foreach (var it in opaque)
                {
                    if (it.InstanceCount == 0) continue;
                    var gs = it.Material.Graph;
                    var mc = it.Material.Cfg;
                    RenderPipeline* graphPipe = gs != null && gs.Ready && mc.ForceGraphGeometry ? GetDepthPipeline(gs, mc.Cull, mc.Cutout) : null;
                    if (graphPipe == null && it.Material.StandardCutout) continue; // alpha-cutout standard materials write depth in ForwardOpaque
                    RenderPipeline* wantPipe = graphPipe != null ? graphPipe : _depthPipe;
                    if (wantPipe != curPipe) { Gpu.Api.RenderPassEncoderSetPipeline(enc, wantPipe); curPipe = wantPipe; }
                    if (graphPipe != null)
                    {
                        SetBg(enc, 0, view.FrameBgSingle);
                        SetBg(enc, 1, it.Material.Bg);
                        SetBgDyn(enc, 2, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                        SetBg(enc, 3, view.SkinBg);
                    }
                    else
                    {
                        SetBg(enc, 0, view.FrameBgSingle);
                        SetBgDyn(enc, 1, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                        SetBg(enc, 2, view.SkinBg);
                    }
                    DrawMeshRange(enc, it.Mesh, it.IndexStart, it.IndexCount, it.InstanceCount);
                }
            });
            for (int l = 0; l < HiZLevels; l++)
            {
                float hs = 0.5f / (1 << l);
                hizH[l] = graph.DeclareTexture(new TextureDesc { Name = $"HiZ{l}", Format = TextureFormat.Rgba16float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.StorageBinding, ScaleX = hs, ScaleY = hs });
            }
            // base level: depth buffer -> half-res max depth
            {
                var b0 = graph.AddComputePass("HiZBase");
                b0.AlwaysExecute = true;
                b0.UseTexture(depthH);
                b0.UseTexture(hizH[0]);
                b0.SetComputeFunc(ctx =>
                {
                    var enc = ctx.Encoder;
                    Gpu.Api.ComputePassEncoderSetPipeline(enc, _hizDepthPipe);
                    var bg = new BindGroupBuilder().Buffer(0, view.FrameUbo).Texture(1, ctx.View(depthH)).Texture(2, ctx.View(hizH[0])).Build(LHiZDepth.Handle, "HiZBase");
                    _tempBgs.Add((IntPtr)bg);
                    Gpu.Api.ComputePassEncoderSetBindGroup(enc, 0, bg, 0, null);
                    int w = ctx.Width(hizH[0]), h = ctx.Height(hizH[0]);
                    Gpu.Api.ComputePassEncoderDispatchWorkgroups(enc, (uint)((w + 7) / 8), (uint)((h + 7) / 8), 1);
                });
            }
            for (int l = 1; l < HiZLevels; l++)
            {
                int li = l;
                var bd = graph.AddComputePass($"HiZDown{li}");
                bd.AlwaysExecute = true;
                bd.UseTexture(hizH[li - 1]);
                bd.UseTexture(hizH[li]);
                bd.SetComputeFunc(ctx =>
                {
                    var enc = ctx.Encoder;
                    Gpu.Api.ComputePassEncoderSetPipeline(enc, _hizDownPipe);
                    var bg = new BindGroupBuilder().Texture(0, ctx.View(hizH[li - 1])).Texture(1, ctx.View(hizH[li])).Build(LHiZDown.Handle, "HiZDown");
                    _tempBgs.Add((IntPtr)bg);
                    Gpu.Api.ComputePassEncoderSetBindGroup(enc, 0, bg, 0, null);
                    int w = ctx.Width(hizH[li]), h = ctx.Height(hizH[li]);
                    Gpu.Api.ComputePassEncoderDispatchWorkgroups(enc, (uint)((w + 7) / 8), (uint)((h + 7) / 8), 1);
                });
            }
            if (indirectSlots > 0)
            {
                var bo = graph.AddComputePass("HiZOcclusion");
                bo.AlwaysExecute = true;
                for (int l = 0; l < HiZLevels; l++) bo.UseTexture(hizH[l]);
                bo.SetComputeFunc(ctx =>
                {
                    var enc = ctx.Encoder;
                    Gpu.Api.ComputePassEncoderSetPipeline(enc, _hizOcclPipe);
                    var bg = new BindGroupBuilder().Buffer(0, view.FrameUbo).Buffer(1, view.DrawInfoBuf).Buffer(2, view.IndirectArgs)
                        .Texture(3, ctx.View(hizH[0])).Texture(4, ctx.View(hizH[1])).Texture(5, ctx.View(hizH[2])).Texture(6, ctx.View(hizH[3])).Texture(7, ctx.View(hizH[4]))
                        .Buffer(8, view.OcclusionCounter).Build(LHiZOccl.Handle, "HiZOcclusion");
                    _tempBgs.Add((IntPtr)bg);
                    Gpu.Api.ComputePassEncoderSetBindGroup(enc, 0, bg, 0, null);
                    Gpu.Api.ComputePassEncoderDispatchWorkgroups(enc, (uint)((indirectSlots + 63) / 64), 1, 1);
                });
            }
        }

        // ---- 3. forward opaque (writes HDR color + scene depth; static Standard items draw indirectly through the Hi-Z args buffer)
        BindGroup* extraBg = null;
        TextureHandle finalHdr = hdrH;
        {
            var b = graph.AddRasterPass("ForwardOpaque");
            b.SetRenderAttachment(hdrH, 0, LoadOp.Clear, StoreOp.Store, clearCol);
            if (depthPrepass) b.SetDepthAttachment(depthH, LoadOp.Load, StoreOp.Store, 1f);
            else b.SetDepthAttachment(depthH, LoadOp.Clear, StoreOp.Store, 1f);
            for (int c = 0; c < cascadeCount; c++) b.UseTexture(shadowH[c]);
            for (int s = 0; s < localShadowCount; s++) b.UseTexture(localShadowH[s]);
            for (int p = 0; p < pointShadowCount; p++) b.UseTexture(pointShadowH[p]);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                var shadows = new TextureView*[4];
                for (int c = 0; c < 4; c++) shadows[c] = c < cascadeCount ? ctx.View(shadowH[c]) : _dummyDepth.View;
                var localViews = new TextureView*[4];
                for (int s = 0; s < 4; s++) localViews[s] = s < localShadowCount ? ctx.View(localShadowH[s]) : _dummyDepth.View;
                var pointViews = new TextureView*[2];
                for (int p = 0; p < 2; p++) pointViews[p] = p < pointShadowCount ? ctx.View(pointShadowH[p]) : _dummyPointShadow.View;
                extraBg = new BindGroupBuilder()
                    .Texture(0, shadows[0]).Texture(1, shadows[1]).Texture(2, shadows[2]).Texture(3, shadows[3])
                    .Sampler(4, GpuSamplers.ShadowCompare)
                    .Texture(5, localViews[0]).Texture(6, localViews[1]).Texture(7, localViews[2]).Texture(8, localViews[3])
                    .Buffer(9, view.SkinBuf)
                    .Buffer(10, view.MorphBuf)
                    .Texture(11, pointViews[0]).Texture(12, pointViews[1])
                    .Sampler(13, GpuSamplers.LinearClamp)
                    .Buffer(14, view.ObjectStore)
                    .Build(LShadowTex.Handle, "Extra");
                _tempBgs.Add((IntPtr)extraBg);
                RenderPipeline* curPipe = _pbrOpaque;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, curPipe);
                SetBg(enc, 0, view.FrameBgPbr);
                SetBg(enc, 3, extraBg);
                foreach (var it in opaque)
                {
                    if (it.InstanceCount == 0) continue;
                    var wantPipe = PickPbrPipeline(it.Material, false);
                    if (wantPipe != curPipe) { Gpu.Api.RenderPassEncoderSetPipeline(enc, wantPipe); curPipe = wantPipe; }
                    SetBg(enc, 1, it.Material.Bg);
                    SetBgDyn(enc, 2, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                    if (it.IndirectSlot >= 0)
                    {
                        Gpu.Api.RenderPassEncoderSetVertexBuffer(enc, 0, it.Mesh.Vb.Handle, 0, it.Mesh.Vb.Size);
                        Gpu.Api.RenderPassEncoderSetIndexBuffer(enc, it.Mesh.Ib.Handle, IndexFormat.Uint32, 0, (ulong)it.Mesh.IndexCount * 4);
                        Gpu.Api.RenderPassEncoderDrawIndexedIndirect(enc, view.IndirectArgs.Handle, (ulong)(it.IndirectSlot * 20));
                    }
                    else DrawMeshRange(enc, it.Mesh, it.IndexStart, it.IndexCount, it.InstanceCount);
                    result.DrawCalls++;
                }
            });
        }

        // ---- 4. SSAO (from opaque depth) + apply to HDR
        if (ssaoOn)
        {
            var b1 = graph.AddRasterPass("SSAO");
            b1.SetRenderAttachment(aoH, 0, LoadOp.Clear, StoreOp.Store, new Color(1, 0, 0, 1));
            b1.UseTexture(depthH);
            b1.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, _ssao);
                var bg = new BindGroupBuilder().Buffer(0, view.FrameUbo).Texture(1, ctx.View(depthH)).Buffer(2, view.ParamsUbo, 0, 16).Build(LSsao.Handle, "SSAO");
                _tempBgs.Add((IntPtr)bg);
                SetBg(enc, 0, bg);
                Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
            });
            var b2 = graph.AddRasterPass("SSAOBlur");
            b2.SetRenderAttachment(aoBlurH, 0, LoadOp.Clear, StoreOp.Store, new Color(1, 0, 0, 1));
            b2.UseTexture(aoH);
            b2.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, _ssaoBlur);
                var bg = new BindGroupBuilder().Buffer(0, view.ParamsUbo, 256, 16).Texture(1, ctx.View(aoH)).Build(LSsaoBlur.Handle, "SSAOBlur");
                _tempBgs.Add((IntPtr)bg);
                SetBg(enc, 0, bg);
                Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
            });
            var b3 = graph.AddRasterPass("SSAOApply");
            b3.SetRenderAttachment(hdrApplyH, 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
            b3.UseTexture(hdrH);
            b3.UseTexture(aoBlurH);
            b3.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, _ssaoApply);
                var bg = new BindGroupBuilder().Texture(0, ctx.View(hdrH)).Texture(1, ctx.View(aoBlurH)).Sampler(2, GpuSamplers.LinearClamp).Build(LSsaoApply.Handle, "SSAOApply");
                _tempBgs.Add((IntPtr)bg);
                SetBg(enc, 0, bg);
                Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
            });
            finalHdr = hdrApplyH;
        }

        // ---- 4b. screen-space reflections (opaque HDR + depth)
        if (settings.Ssr)
        {
            var ssrH = graph.DeclareTexture(new TextureDesc { Name = "SSR", Format = TextureFormat.Rgba16float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding });
            var ssrSrc = finalHdr;
            var b = graph.AddRasterPass("SSR");
            b.SetRenderAttachment(ssrH, 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
            b.UseTexture(ssrSrc);
            b.UseTexture(depthH);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, _ssr);
                var bg = new BindGroupBuilder().Buffer(0, view.FrameUbo).Texture(1, ctx.View(ssrSrc)).Texture(2, ctx.View(depthH))
                    .Sampler(3, GpuSamplers.LinearClamp).Buffer(4, view.ParamsUbo, 1792, 16).Build(LSsr.Handle, "SSR");
                _tempBgs.Add((IntPtr)bg);
                SetBg(enc, 0, bg);
                Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
            });
            finalHdr = ssrH;
        }

        // ---- 4c. decals (projected onto opaque surfaces using the scene depth buffer)
        if (decals.Count > 0)
        {
            var decSrc = finalHdr;
            var b = graph.AddRasterPass("Decals");
            b.SetRenderAttachment(finalHdr, 0, LoadOp.Load, StoreOp.Store);
            b.UseTexture(depthH);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, _decalPipe);
                Gpu.Api.RenderPassEncoderSetVertexBuffer(enc, 0, _cubeVb.Handle, 0, _cubeVb.Size);
                Gpu.Api.RenderPassEncoderSetIndexBuffer(enc, _cubeIb.Handle, IndexFormat.Uint32, 0, (ulong)_cubeIndexCount * 4);
                for (int di = 0; di < decals.Count; di++)
                {
                    var d = decals[di];
                    var tex = !string.IsNullOrEmpty(d.AlbedoMap) ? GetTexture(d.AlbedoMap, _whiteSrgb, true) : _whiteSrgb;
                    var bg = new BindGroupBuilder().Buffer(0, view.FrameUbo).Buffer(1, view.DecalUbo, (ulong)(di * 256), 256)
                        .Texture(2, ctx.View(depthH)).Texture(3, tex).Sampler(4, GpuSamplers.LinearClamp).Build(LDecal.Handle, "Decal");
                    _tempBgs.Add((IntPtr)bg);
                    SetBg(enc, 0, bg);
                    Gpu.Api.RenderPassEncoderDrawIndexed(enc, _cubeIndexCount, 1, 0, 0, 0);
                    result.DrawCalls++;
                }
            });
            _ = decSrc;
        }

        // ---- 5. transparent (after opaque depth; blended over finalHdr)
        if (transparent.Count > 0)
        {
            var b = graph.AddRasterPass("ForwardTransparent");
            b.SetRenderAttachment(finalHdr, 0, LoadOp.Load, StoreOp.Store);
            b.SetDepthAttachment(depthH, LoadOp.Load, StoreOp.Store, 1f);
            for (int c = 0; c < cascadeCount; c++) b.UseTexture(shadowH[c]);
            for (int s = 0; s < localShadowCount; s++) b.UseTexture(localShadowH[s]);
            for (int p = 0; p < pointShadowCount; p++) b.UseTexture(pointShadowH[p]);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                RenderPipeline* curPipe = _pbrTransparent;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, curPipe);
                SetBg(enc, 0, view.FrameBgPbr);
                SetBg(enc, 3, extraBg);
                foreach (var it in transparent)
                {
                    var wantPipe = PickPbrPipeline(it.Material, true);
                    if (wantPipe != curPipe) { Gpu.Api.RenderPassEncoderSetPipeline(enc, wantPipe); curPipe = wantPipe; }
                    SetBg(enc, 1, it.Material.Bg);
                    SetBgDyn(enc, 2, view.ObjectBg, (uint)(it.ObjectIndex * ObjectStride));
                    DrawMeshRange(enc, it.Mesh, it.IndexStart, it.IndexCount);
                    result.DrawCalls++;
                }
            });
        }

        // ---- 6. skybox
        if (camera.ClearSkybox)
        {
            var b = graph.AddRasterPass("Skybox");
            b.SetRenderAttachment(finalHdr, 0, LoadOp.Load, StoreOp.Store);
            b.SetDepthAttachment(depthH, LoadOp.Load, StoreOp.Store, 1f);
            var skyGraph = !string.IsNullOrEmpty(settings.SkyGraphGuid) ? GetSkyShader(settings.SkyGraphGuid) : null;
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                RenderPipeline* skyPipe = skyGraph != null && skyGraph.Ready ? skyGraph.SkyPipe : _skybox;
                if (skyGraph != null && skyGraph.Ready) result.SkyGraphUsed = true;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, skyPipe);
                SetBg(enc, 0, view.FrameBgSky);
                Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
                result.DrawCalls++;
            });
        }

        // ---- 7. editor grid
        if (settings.ShowGrid)
        {
            var b = graph.AddRasterPass("EditorGrid");
            b.SetRenderAttachment(finalHdr, 0, LoadOp.Load, StoreOp.Store);
            b.SetDepthAttachment(depthH, LoadOp.Load, StoreOp.Store, 1f);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, _grid);
                SetBg(enc, 0, view.FrameBgSingle);
                Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
            });
        }

        // ---- 7b. GPU particles (analytic billboards, additive / alpha blended over the scene)
        if (particleSystems.Count > 0)
        {
            var b = graph.AddRasterPass("Particles");
            b.SetRenderAttachment(finalHdr, 0, LoadOp.Load, StoreOp.Store);
            b.SetDepthAttachment(depthH, LoadOp.Load, StoreOp.Store, 1f);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                for (int pi = 0; pi < particleSystems.Count; pi++)
                {
                    var ps = particleSystems[pi];
                    Gpu.Api.RenderPassEncoderSetPipeline(enc, ps.Additive ? _particleAddPipe : _particleAlphaPipe);
                    var tex = !string.IsNullOrEmpty(ps.TextureGuid) ? GetTexture(ps.TextureGuid, _particleWhite, true) : _particleWhite;
                    var bg = new BindGroupBuilder().Buffer(0, view.FrameUbo).Buffer(1, view.ParticleUbo, (ulong)(pi * 256), 256)
                        .Texture(2, tex).Sampler(3, GpuSamplers.LinearClamp).Build(LParticle.Handle, "Particle");
                    _tempBgs.Add((IntPtr)bg);
                    SetBg(enc, 0, bg);
                    Gpu.Api.RenderPassEncoderDraw(enc, 6, (uint)Mathf.Clamp(ps.MaxParticles, 1, 512), 0, 0);
                    result.DrawCalls++;
                }
            });
        }

        // ---- 8. temporal anti-aliasing resolve (HDR history with camera reprojection + neighborhood clamp)
        TextureHandle taaH = default;
        bool taaHasHist = false;
        if (taaOn)
        {
            taaH = graph.DeclareTexture(new TextureDesc { Name = "TAA", Format = TextureFormat.Rgba16float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding, Persistent = true });
            taaHasHist = !taaReset && view.TaaTex != null && view.TaaTex.Width == width && view.TaaTex.Height == height;
            TextureHandle histH = taaHasHist ? graph.ImportTexture("TaaHistory", view.TaaTex) : default;
            var taaSrc = finalHdr;
            var b = graph.AddRasterPass("TAA");
            b.SetRenderAttachment(taaH, 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
            b.UseTexture(taaSrc);
            b.UseTexture(depthH);
            if (taaHasHist) b.UseTexture(histH);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, _taa);
                var bg = new BindGroupBuilder().Buffer(0, view.FrameUbo).Texture(1, ctx.View(taaSrc))
                    .Texture(2, taaHasHist ? ctx.View(histH) : ctx.View(taaSrc)).Texture(3, ctx.View(depthH))
                    .Sampler(4, GpuSamplers.LinearClamp).Buffer(5, view.ParamsUbo, 1536, 16).Build(LTaa.Handle, "TAA");
                _tempBgs.Add((IntPtr)bg);
                SetBg(enc, 0, bg);
                Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
            });
            finalHdr = taaH;
        }

        // ---- 8a. custom post-process graph (shaderType: post)
        if (!string.IsNullOrEmpty(settings.PostGraphGuid))
        {
            var ps = GetPostShader(settings.PostGraphGuid);
            if (ps != null && ps.Ready)
            {
                var postH = graph.DeclareTexture(new TextureDesc { Name = "PostFX", Format = TextureFormat.Rgba16float, Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding });
                var postSrc = finalHdr;
                var b = graph.AddRasterPass("PostGraph");
                b.SetRenderAttachment(postH, 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
                b.UseTexture(postSrc);
                b.UseTexture(depthH);
                b.SetRenderFunc(ctx =>
                {
                    var enc = ctx.Encoder;
                    Gpu.Api.RenderPassEncoderSetPipeline(enc, ps.Pipe);
                    var bg = new BindGroupBuilder().Buffer(0, view.FrameUbo).Texture(1, ctx.View(postSrc)).Texture(2, ctx.View(depthH)).Sampler(3, GpuSamplers.LinearClamp).Build(LPost.Handle, "PostGraph");
                    _tempBgs.Add((IntPtr)bg);
                    SetBg(enc, 0, bg);
                    Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
                });
                finalHdr = postH;
                result.PostGraphUsed = true;
            }
        }

        // ---- 8b. automatic exposure (luminance histogram + temporal adaptation)
        if (settings.AutoExposure)
        {
            var b1 = graph.AddComputePass("AutoExposureHistogram");
            b1.AlwaysExecute = true;
            b1.UseTexture(finalHdr);
            b1.SetComputeFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.ComputePassEncoderSetPipeline(enc, _expHistPipe);
                var bg = new BindGroupBuilder().Buffer(0, view.ExpParamUbo).Texture(1, ctx.View(finalHdr)).Buffer(2, view.ExpPartial).Build(LExpHist.Handle, "ExpHist");
                _tempBgs.Add((IntPtr)bg);
                Gpu.Api.ComputePassEncoderSetBindGroup(enc, 0, bg, 0, null);
                Gpu.Api.ComputePassEncoderDispatchWorkgroups(enc, 32, 18, 1);
            });
            var b2 = graph.AddComputePass("AutoExposureAdapt");
            b2.AlwaysExecute = true;
            b2.SetComputeFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.ComputePassEncoderSetPipeline(enc, _expAdaptPipe);
                var bg = new BindGroupBuilder().Buffer(0, view.ExpParamUbo).Buffer(1, view.ExpPartial).Buffer(2, view.ExpState).Build(LExpAdapt.Handle, "ExpAdapt");
                _tempBgs.Add((IntPtr)bg);
                Gpu.Api.ComputePassEncoderSetBindGroup(enc, 0, bg, 0, null);
                Gpu.Api.ComputePassEncoderDispatchWorkgroups(enc, 1, 1, 1);
            });
        }

        // ---- 9. bloom chain
        if (bloomOn)
        {
            {
                var b = graph.AddRasterPass("BloomPrefilter");
                b.SetRenderAttachment(bloomH[0], 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
                b.UseTexture(finalHdr);
                b.SetRenderFunc(ctx =>
                {
                    var enc = ctx.Encoder;
                    Gpu.Api.RenderPassEncoderSetPipeline(enc, _bloomPrefilter);
                    var bg = new BindGroupBuilder().Sampler(0, GpuSamplers.LinearClamp).Texture(1, ctx.View(finalHdr)).Buffer(2, view.ParamsUbo, 512, 16).Build(LBloom.Handle, "BloomPre");
                    _tempBgs.Add((IntPtr)bg);
                    SetBg(enc, 0, bg);
                    Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
                });
            }
            for (int i = 1; i < BloomLevels; i++)
            {
                int li = i;
                var b = graph.AddRasterPass($"BloomDown{i}");
                b.SetRenderAttachment(bloomH[li], 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
                b.UseTexture(bloomH[li - 1]);
                b.SetRenderFunc(ctx =>
                {
                    var enc = ctx.Encoder;
                    Gpu.Api.RenderPassEncoderSetPipeline(enc, _bloomDown);
                    var bg = new BindGroupBuilder().Sampler(0, GpuSamplers.LinearClamp).Texture(1, ctx.View(bloomH[li - 1])).Buffer(2, view.ParamsUbo, 512, 16).Build(LBloom.Handle, "BloomDown");
                    _tempBgs.Add((IntPtr)bg);
                    SetBg(enc, 0, bg);
                    Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
                });
            }
            for (int i = BloomLevels - 1; i >= 1; i--)
            {
                int li = i;
                var b = graph.AddRasterPass($"BloomUp{i}");
                b.SetRenderAttachment(bloomH[li - 1], 0, LoadOp.Load, StoreOp.Store);
                b.UseTexture(bloomH[li]);
                b.SetRenderFunc(ctx =>
                {
                    var enc = ctx.Encoder;
                    Gpu.Api.RenderPassEncoderSetPipeline(enc, _bloomUp);
                    var bg = new BindGroupBuilder().Sampler(0, GpuSamplers.LinearClamp).Texture(1, ctx.View(bloomH[li])).Buffer(2, view.ParamsUbo, 768, 16).Build(LBloom.Handle, "BloomUp");
                    _tempBgs.Add((IntPtr)bg);
                    SetBg(enc, 0, bg);
                    Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
                });
            }
        }

        // ---- 10. tonemap
        {
            var b = graph.AddRasterPass("Tonemap");
            b.SetRenderAttachment(ldrH, 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
            b.UseTexture(finalHdr);
            if (bloomOn) b.UseTexture(bloomH[0]);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, _tonemap);
                var bg = new BindGroupBuilder()
                    .Buffer(0, view.ParamsUbo, 1024, 48)
                    .Texture(1, ctx.View(finalHdr))
                    .Texture(2, bloomOn ? ctx.View(bloomH[0]) : _blackSrgb.View)
                    .Sampler(3, GpuSamplers.LinearClamp)
                    .Texture(4, lutGpu != null ? lutGpu.Tex.View : _dummyLut.View)
                    .Buffer(5, view.ExpState)
                    .Build(LTonemap.Handle, "Tonemap");
                _tempBgs.Add((IntPtr)bg);
                SetBg(enc, 0, bg);
                Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
            });
        }

        // ---- 11. FXAA
        {
            var b = graph.AddRasterPass("FXAA");
            b.SetRenderAttachment(finalH, 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
            b.UseTexture(ldrH);
            b.SetRenderFunc(ctx =>
            {
                var enc = ctx.Encoder;
                Gpu.Api.RenderPassEncoderSetPipeline(enc, _fxaa);
                var bg = new BindGroupBuilder().Buffer(0, view.ParamsUbo, 1280, 16).Texture(1, ctx.View(ldrH)).Sampler(2, GpuSamplers.LinearClamp).Build(LFxaa.Handle, "FXAA");
                _tempBgs.Add((IntPtr)bg);
                SetBg(enc, 0, bg);
                Gpu.Api.RenderPassEncoderDraw(enc, 3, 1, 0, 0);
            });
        }

        // ---- 12. selection silhouette outline
        if (selOutline)
        {
            var mp = graph.AddRasterPass("SelectionMask");
            mp.SetRenderAttachment(selMaskH, 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
            mp.SetRenderFunc(ctx =>
            {
                var enc2 = ctx.Encoder;
                RenderPipeline* curPipe = _selMask;
                Gpu.Api.RenderPassEncoderSetPipeline(enc2, curPipe);
                foreach (var sm in selMeshes)
                {
                    // graph materials with vertex displacement / cutout / custom culling use their own selection-mask shader
                    var gs = sm.mat?.Graph;
                    var mc = sm.mat != null ? sm.mat.Cfg : default;
                    RenderPipeline* graphPipe = gs != null && gs.Ready && mc.ForceGraphGeometry ? GetMaskPipeline(gs, mc.Cull) : null;
                    var wantPipe = graphPipe != null ? graphPipe : _selMask;
                    if (wantPipe != curPipe) { Gpu.Api.RenderPassEncoderSetPipeline(enc2, wantPipe); curPipe = wantPipe; }
                    SetBg(enc2, 0, view.FrameBgSingle);
                    if (graphPipe != null)
                    {
                        // PL_GraphDepth: 0 frame, 1 material, 2 object, 3 skin/morph
                        SetBg(enc2, 1, sm.mat.Bg);
                        SetBgDyn(enc2, 2, view.ObjectBg, (uint)(sm.objIndex * ObjectStride));
                        SetBg(enc2, 3, view.SkinBg);
                    }
                    else
                    {
                        SetBgDyn(enc2, 1, view.ObjectBg, (uint)(sm.objIndex * ObjectStride));
                        SetBg(enc2, 2, view.SkinBg);
                    }
                    DrawMeshRange(enc2, sm.mesh, sm.indexStart, sm.indexCount);
                    result.DrawCalls++;
                }
            });
            var op = graph.AddRasterPass("SelectionOutline");
            op.SetRenderAttachment(outlineH, 0, LoadOp.Clear, StoreOp.Store, new Color(0, 0, 0, 1));
            op.UseTexture(finalH);
            op.UseTexture(selMaskH);
            op.SetRenderFunc(ctx =>
            {
                var enc2 = ctx.Encoder;
                view.OutlineUbo.WriteStruct(new Vector4(1f / width, 1f / height, settings.SelectionThickness, 0f));
                Gpu.Api.RenderPassEncoderSetPipeline(enc2, _outline);
                var bg = new BindGroupBuilder().Buffer(0, view.OutlineUbo).Texture(1, ctx.View(finalH)).Texture(2, ctx.View(selMaskH)).Sampler(3, GpuSamplers.LinearClamp).Build(LOutline.Handle, "Outline");
                _tempBgs.Add((IntPtr)bg);
                SetBg(enc2, 0, bg);
                Gpu.Api.RenderPassEncoderDraw(enc2, 3, 1, 0, 0);
            });
        }

        // ---------------------------------------------------------------- execute
        var enc = Gpu.Api.DeviceCreateCommandEncoder(Gpu.Device, new CommandEncoderDescriptor());
        graph.Execute(enc, width, height);
        var cb = Gpu.Api.CommandEncoderFinish(enc, new CommandBufferDescriptor());
        Gpu.Api.QueueSubmit(Gpu.Queue, 1, &cb);
        Gpu.Api.CommandBufferRelease(cb);
        Gpu.Api.CommandEncoderRelease(enc);

        // swap outputs & dispose stale persistent textures (FXAA output and outline output tracked separately)
        var newLdr = graph.GetTexture(ldrH);
        if (view.LdrTex != null && view.LdrTex != newLdr) view.LdrTex.Dispose();
        view.LdrTex = newLdr;
        var nb = graph.GetTexture(finalH);
        if (view.FxaaTex != null && view.FxaaTex != nb) view.FxaaTex.Dispose();
        view.FxaaTex = nb;
        if (taaOn && taaH.IsValid)
        {
            var ntaa = graph.GetTexture(taaH);
            if (ntaa != null)
            {
                if (view.TaaTex != null && view.TaaTex != ntaa) view.TaaTex.Dispose();
                view.TaaTex = ntaa;
            }
            view.TaaFrames++;
            view.TaaW = width; view.TaaH = height;
        }
        else view.TaaFrames = 0;
        if (settings.AutoExposure)
        {
            view.ExpFrames++; view.ExpW = width; view.ExpH = height; view.LastExpTime = time;
        }
        else view.ExpFrames = 0;
        view.PrevViewProj = viewProj;
        view.HasPrevView = true;
        var no = graph.GetTexture(outlineH);
        if (view.OutlineTex != null && view.OutlineTex != no) view.OutlineTex.Dispose();
        view.OutlineTex = no;
        var newFinal = no ?? nb;
        view.FinalTex = newFinal;
        for (int c = 0; c < 4; c++)
        {
            var nt = graph.GetTexture(shadowH[c]);
            if (view.ShadowTex[c] != null && view.ShadowTex[c] != nt) view.ShadowTex[c].Dispose();
            view.ShadowTex[c] = nt;
            var nl = graph.GetTexture(localShadowH[c]);
            if (view.LocalShadowTex[c] != null && view.LocalShadowTex[c] != nl) view.LocalShadowTex[c].Dispose();
            view.LocalShadowTex[c] = nl;
        }
        for (int p = 0; p < 2; p++)
        {
            var np = graph.GetTexture(pointShadowH[p]);
            if (np != null)
            {
                if (view.PointShadowTex[p] != null && view.PointShadowTex[p] != np) view.PointShadowTex[p].Dispose();
                view.PointShadowTex[p] = np;
            }
        }
        result.Final = newFinal; result.Ldr = newLdr;
        var passNames = graph.GetPassNames().ToArray();
        result.PassNames = passNames;
        result.PassesExecuted = passNames.Length;
        return result;
    }

    /// <summary>Reads the number of draws culled by the Hi-Z occlusion test in the last frame of a view (small 4-byte GPU readback; for tests / diagnostics).</summary>
    public uint ReadOcclusionCount(RenderViewId viewId)
    {
        var view = _views[(int)viewId];
        if (view.OcclusionCounter == null || !Initialized) return 0;
        var bytes = ReadBuffer(view.OcclusionCounter);
        return bytes != null && bytes.Length >= 4 ? BitConverter.ToUInt32(bytes, 0) : 0;
    }

    /// <summary>Reads the final LDR image of the last rendered frame of a view back to CPU RGBA8 pixels (top-left origin,
    /// tightly packed, no row padding). Used by the --render-test golden screenshot regression.</summary>
    public byte[] ReadbackFinal(RenderViewId viewId, int width, int height)
    {
        var view = _views[(int)viewId];
        var tex = view.FinalTex;
        if (tex == null) return null;
        width = Math.Min(width, tex.Width); height = Math.Min(height, tex.Height);
        uint bytesPerRow = (uint)((width * 4 + 255) / 256 * 256);
        ulong size = (ulong)bytesPerRow * (ulong)height;
        var buf = GpuUtil.CreateBuffer(BufferUsage.CopyDst | BufferUsage.MapRead, size, "FinalReadback");
        var enc = Gpu.Api.DeviceCreateCommandEncoder(Gpu.Device, new CommandEncoderDescriptor());
        var src = new ImageCopyTexture { Texture = tex.Handle, MipLevel = 0, Origin = new Origin3D(), Aspect = TextureAspect.All };
        var dst = new ImageCopyBuffer { Buffer = buf.Handle, Layout = new TextureDataLayout { Offset = 0, BytesPerRow = bytesPerRow, RowsPerImage = (uint)height } };
        var ext = new Extent3D { Width = (uint)width, Height = (uint)height, DepthOrArrayLayers = 1 };
        Gpu.Api.CommandEncoderCopyTextureToBuffer(enc, &src, &dst, &ext);
        var cb = Gpu.Api.CommandEncoderFinish(enc, new CommandBufferDescriptor());
        Gpu.Api.QueueSubmit(Gpu.Queue, 1, &cb);
        Gpu.Api.CommandBufferRelease(cb); Gpu.Api.CommandEncoderRelease(enc);
        byte[] raw = buf.ReadAll();
        buf.Dispose();
        var outp = new byte[width * height * 4];
        for (int y = 0; y < height; y++) System.Buffer.BlockCopy(raw, (int)(y * bytesPerRow), outp, y * width * 4, width * 4);
        return outp;
    }

    // ================================================================== debug
    public static byte[] ReadBuffer(GpuBuffer src)
    {
        var tmp = GpuUtil.CreateBuffer(BufferUsage.CopyDst | BufferUsage.MapRead, src.Size, "Readback");
        var enc = Gpu.Api.DeviceCreateCommandEncoder(Gpu.Device, new CommandEncoderDescriptor());
        Gpu.Api.CommandEncoderCopyBufferToBuffer(enc, src.Handle, 0, tmp.Handle, 0, src.Size);
        var cb = Gpu.Api.CommandEncoderFinish(enc, new CommandBufferDescriptor());
        Gpu.Api.QueueSubmit(Gpu.Queue, 1, &cb);
        var data = tmp.ReadAll();
        tmp.Dispose();
        return data;
    }
    public byte[] DebugReadClusterCounts(int view = 0) => ReadBuffer(_views[view].CountsBuf);
    public byte[] DebugReadLights(int view = 0) => ReadBuffer(_views[view].LightsBuf);

    // ================================================================== helpers
    static void SetBg(RenderPassEncoder* p, uint index, BindGroup* bg) => Gpu.Api.RenderPassEncoderSetBindGroup(p, index, bg, 0, null);
    static void SetBgDyn(RenderPassEncoder* p, uint index, BindGroup* bg, uint offset)
    {
        uint o = offset;
        Gpu.Api.RenderPassEncoderSetBindGroup(p, index, bg, 1, &o);
    }
    static void DrawMesh(RenderPassEncoder* p, MeshGpu mesh)
    {
        Gpu.Api.RenderPassEncoderSetVertexBuffer(p, 0, mesh.Vb.Handle, 0, mesh.Vb.Size);
        Gpu.Api.RenderPassEncoderSetIndexBuffer(p, mesh.Ib.Handle, IndexFormat.Uint32, 0, (ulong)mesh.IndexCount * 4);
        Gpu.Api.RenderPassEncoderDrawIndexed(p, mesh.IndexCount, 1, 0, 0, 0);
    }
    static void DrawMeshRange(RenderPassEncoder* p, MeshGpu mesh, int indexStart, int indexCount, int instanceCount = 1)
    {
        if (indexCount <= 0 || instanceCount <= 0) return;
        Gpu.Api.RenderPassEncoderSetVertexBuffer(p, 0, mesh.Vb.Handle, 0, mesh.Vb.Size);
        Gpu.Api.RenderPassEncoderSetIndexBuffer(p, mesh.Ib.Handle, IndexFormat.Uint32, 0, (ulong)mesh.IndexCount * 4);
        Gpu.Api.RenderPassEncoderDrawIndexed(p, (uint)indexCount, (uint)instanceCount, (uint)indexStart, 0, 0);
    }

    /// <summary>Collects the skeleton's bone transforms in depth-first pre-order (matches ModelAsset.Bones order).</summary>
    static void CollectBones(Transform t, List<Transform> outList)
    {
        for (int i = 0; i < t.ChildCount; i++)
        {
            var c = t.GetChild(i);
            outList.Add(c);
            CollectBones(c, outList);
        }
    }

    public void Dispose()
    {
        DisposeR6();
        ReleaseTempBindGroups();
        foreach (var v in _views)
        {
            v.FxaaTex?.Dispose(); v.OutlineTex?.Dispose(); v.LdrTex?.Dispose(); v.OutlineUbo?.Dispose();
            v.TaaTex?.Dispose(); v.ExpPartial?.Dispose(); v.ExpState?.Dispose(); v.ExpParamUbo?.Dispose(); v.IndirectArgs?.Dispose(); v.DrawInfoBuf?.Dispose(); v.OcclusionCounter?.Dispose(); v.DecalUbo?.Dispose(); v.ParticleUbo?.Dispose();
            foreach (var s in v.ShadowTex) s?.Dispose();
            foreach (var s in v.LocalShadowTex) s?.Dispose();
            foreach (var s in v.PointShadowTex) s?.Dispose();
            if (v.FrameBgPbr != null) Gpu.Api.BindGroupRelease(v.FrameBgPbr);
            if (v.FrameBgSky != null) Gpu.Api.BindGroupRelease(v.FrameBgSky);
            if (v.PointShadowFrameBg != null) Gpu.Api.BindGroupRelease(v.PointShadowFrameBg);
            v.FrameUbo?.Dispose(); v.LightsBuf?.Dispose(); v.CountsBuf?.Dispose(); v.IndicesBuf?.Dispose(); v.ObjectUbo?.Dispose(); v.ObjectStore?.Dispose(); v.ShadowUbo?.Dispose(); v.LocalShadowUbo?.Dispose(); v.PointShadowUbo?.Dispose(); v.ParamsUbo?.Dispose(); v.SkinBuf?.Dispose(); v.MorphBuf?.Dispose();
        }
        foreach (var e in _envs.Values) e.Tex?.Dispose();
        _envs.Clear();
        _dummyEnv?.Dispose(); _dummyPointShadow?.Dispose();
        foreach (var m in _meshes.Values) { m?.Vb?.Dispose(); m?.Ib?.Dispose(); }
        foreach (var m in _modelMeshes.Values) { m?.Vb?.Dispose(); m?.Ib?.Dispose(); }
        foreach (var t in _textures.Values) t?.Dispose();
        foreach (var gs in _graphShaders.Values) ReleaseGraphShader(gs);
        _graphShaders.Clear();
        RenderGraph.TrimPool();
        Initialized = false;
    }
}

/// <summary>Camera frustum for view-frustum culling.</summary>
public struct Frustum
{
    Vector4[] _planes;

    public static Frustum FromViewProj(Matrix4x4 m)
    {
        // rows of the column-major matrix
        Vector4 r0 = new(m.m0, m.m4, m.m8, m.m12);
        Vector4 r1 = new(m.m1, m.m5, m.m9, m.m13);
        Vector4 r2 = new(m.m2, m.m6, m.m10, m.m14);
        Vector4 r3 = new(m.m3, m.m7, m.m11, m.m15);
        var f = new Frustum { _planes = new Vector4[6] };
        f._planes[0] = Normalize(r3 + r0); // left
        f._planes[1] = Normalize(r3 - r0); // right
        f._planes[2] = Normalize(r3 + r1); // bottom
        f._planes[3] = Normalize(r3 - r1); // top
        f._planes[4] = Normalize(r2);      // near (z >= 0)
        f._planes[5] = Normalize(r3 - r2); // far  (z <= w)
        return f;
    }
    static Vector4 Normalize(Vector4 p) { float l = MathF.Sqrt(p.x * p.x + p.y * p.y + p.z * p.z); return l > 1e-8f ? p / l : p; }

    public bool TestSphere(Vector3 c, float radius)
    {
        for (int i = 0; i < 6; i++)
        {
            var p = _planes[i];
            if (p.x * c.x + p.y * c.y + p.z * c.z + p.w < -radius) return false;
        }
        return true;
    }
}
