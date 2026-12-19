using System.Buffers.Binary;
using Silk.NET.WebGPU;
using Orion.Assets;
using static Orion.Rendering.RenderConst;

namespace Orion.Rendering;

// R6 material ecosystem: full-screen post-process graphs (shaderType "post"), procedural sky graphs (shaderType "sky")
// with equirectangular sky capture feeding the SH9 / reflection-mip IBL environment, decals and GPU particles.
public sealed unsafe partial class SceneRenderer
{
    GpuBindGroupLayout LPost, LDecal, LParticle;
    PipelineLayout* PL_Post, PL_Decal, PL_Particle;
    RenderPipeline* _decalPipe, _particleAddPipe, _particleAlphaPipe;
    GpuBuffer _skyCaptureUbo;
    GpuTexture _skyCaptureTex;
    GpuTexture _particleWhite;   // 1x1 white texture for particle systems without a sprite texture
    GpuTexture _dummyNormalMap;  // unused placeholder
    readonly Dictionary<string, PostShaderGpu> _postShaders = new();
    readonly Dictionary<string, SkyShaderGpu> _skyShaders = new();
    readonly Dictionary<string, int> _skyEnvKeys = new();
    GpuBuffer _cubeVb, _cubeIb;
    uint _cubeIndexCount;
    public int LastDecalCount { get; private set; }
    public int LastParticleSystems { get; private set; }

    sealed class PostShaderGpu
    {
        public string Guid = "", KeywordKey = "", Error = "";
        public ShaderGraphData Graph;
        public GpuShader Module;
        public RenderPipeline* Pipe;
        public bool Ready => string.IsNullOrEmpty(Error) && Module?.Module != null && Pipe != null;
    }

    sealed class SkyShaderGpu
    {
        public string Guid = "", KeywordKey = "", Error = "";
        public ShaderGraphData Graph;
        public GpuShader Module;
        public RenderPipeline* SkyPipe, CapturePipe;
        public bool Ready => string.IsNullOrEmpty(Error) && Module?.Module != null && SkyPipe != null && CapturePipe != null;
    }

    void InitR6()
    {
        var VF = ShaderStage.Vertex | ShaderStage.Fragment;
        var F = ShaderStage.Fragment;
        LPost = GpuFactory.CreateBindGroupLayout("LPost", (0, F, BglKind.Uniform), (1, F, BglKind.Texture2D), (2, F, BglKind.TextureDepth2D), (3, F, BglKind.SamplerFiltering));
        PL_Post = GpuFactory.CreatePipelineLayout(LPost.Handle);
        LDecal = GpuFactory.CreateBindGroupLayout("LDecal", (0, VF, BglKind.Uniform), (1, VF, BglKind.Uniform), (2, F, BglKind.TextureDepth2D), (3, F, BglKind.Texture2D), (4, F, BglKind.SamplerFiltering));
        PL_Decal = GpuFactory.CreatePipelineLayout(LDecal.Handle);
        LParticle = GpuFactory.CreateBindGroupLayout("LParticle", (0, VF, BglKind.Uniform), (1, VF, BglKind.Uniform), (2, VF, BglKind.Texture2D), (3, VF, BglKind.SamplerFiltering));
        PL_Particle = GpuFactory.CreatePipelineLayout(LParticle.Handle);

        var decal = ShaderLibrary.Get("Decal");
        _decalPipe = GpuFactory.CreateRasterPipeline("Decal Projector", decal.Module, "vs_main", "fs_main", PL_Decal, new[] { _meshLayout }, new[] { TextureFormat.Rgba16float }, null,
            BlendKind.Alpha, CullMode.Back, depthWrite: false, depthTest: false);
        var particle = ShaderLibrary.Get("Particle");
        _particleAddPipe = GpuFactory.CreateRasterPipeline("Particle Additive", particle.Module, "vs_main", "fs_main", PL_Particle, null, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.Additive, CullMode.None, depthWrite: false, depthTest: true, depthCompare: CompareFunction.LessEqual);
        _particleAlphaPipe = GpuFactory.CreateRasterPipeline("Particle Alpha", particle.Module, "vs_main", "fs_main", PL_Particle, null, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.Alpha, CullMode.None, depthWrite: false, depthTest: true, depthCompare: CompareFunction.LessEqual);

        _skyCaptureUbo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 1280, "SkyCaptureFrame");
        _skyCaptureTex = new GpuTexture(128, 64, TextureFormat.Rgba16float, TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc, "SkyCaptureEnv");
        _particleWhite = new GpuTexture(1, 1, TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, "ParticleWhite");
        _particleWhite.Upload(new byte[] { 255, 255, 255, 255 });
        _dummyNormalMap = _particleWhite;

        // unit cube (-0.5..0.5) for decal projector volumes, packed in the 36-byte GPU vertex layout
        var verts = new List<Vertex>();
        var idx = new List<uint>();
        Vector3[] normals = { new(0, 0, 1), new(0, 0, -1), new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0) };
        for (int f = 0; f < 6; f++)
        {
            Vector3 n = normals[f];
            Vector3 u = MathF.Abs(n.y) > 0.5f ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0);
            Vector3 v = Vector3.Cross(n, u);
            Vector3 c = n * 0.5f;
            uint b = (uint)(f * 4);
            verts.Add(new Vertex(c - u * 0.5f - v * 0.5f, n, new Vector4(u.x, u.y, u.z, 1), new Vector2(0, 0)));
            verts.Add(new Vertex(c + u * 0.5f - v * 0.5f, n, new Vector4(u.x, u.y, u.z, 1), new Vector2(1, 0)));
            verts.Add(new Vertex(c + u * 0.5f + v * 0.5f, n, new Vector4(u.x, u.y, u.z, 1), new Vector2(1, 1)));
            verts.Add(new Vertex(c - u * 0.5f + v * 0.5f, n, new Vector4(u.x, u.y, u.z, 1), new Vector2(0, 1)));
            idx.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
        }
        _cubeVb = GpuUtil.CreateBuffer(BufferUsage.Vertex | BufferUsage.CopyDst, (ulong)(verts.Count * GpuVertexStride), "DecalCubeVB");
        _cubeVb.Write(PackVertices(verts.ToArray()));
        _cubeIb = GpuUtil.CreateBuffer(BufferUsage.Index | BufferUsage.CopyDst, (ulong)(idx.Count * 4), "DecalCubeIB");
        _cubeIb.Write(idx.ToArray());
        _cubeIndexCount = (uint)idx.Count;
    }

    void DisposeR6()
    {
        _skyCaptureUbo?.Dispose(); _skyCaptureTex?.Dispose(); _particleWhite?.Dispose(); _cubeVb?.Dispose(); _cubeIb?.Dispose();
        foreach (var ps in _postShaders.Values) if (ps.Pipe != null) Gpu.Api.RenderPipelineRelease(ps.Pipe);
        foreach (var ss in _skyShaders.Values)
        {
            if (ss.SkyPipe != null) Gpu.Api.RenderPipelineRelease(ss.SkyPipe);
            if (ss.CapturePipe != null) Gpu.Api.RenderPipelineRelease(ss.CapturePipe);
        }
    }

    PostShaderGpu GetPostShader(string guid, string keywordKey = "")
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = guid + "|" + (keywordKey ?? "");
        if (_postShaders.TryGetValue(key, out var ps)) return ps;
        var gd = AssetDatabase.LoadShaderGraph(guid);
        ps = new PostShaderGpu { Guid = guid, KeywordKey = keywordKey ?? "", Graph = gd };
        _postShaders[key] = ps;
        if (gd == null) { ps.Error = "post shader graph asset not found"; return ps; }
        var kws = string.IsNullOrEmpty(keywordKey) ? null : keywordKey.Split(',');
        var res = ShaderGraphCompiler.CompilePost(gd, ShaderLibrary.GetRaw("PostGraph") ?? "", kws);
        if (!res.Ok) { ps.Error = res.ErrorText; Debug.LogError($"Post Shader Graph '{gd.Name}' compile error:\n{ps.Error}"); return ps; }
        string exp = ShaderLibrary.ExpandText(res.Wgsl);
        var sh = GpuFactory.CreateShader("PostGraph:" + gd.Name, exp);
        ps.Module = sh;
        if (!string.IsNullOrEmpty(sh.Error) || sh.Module == null) { ps.Error = string.IsNullOrEmpty(sh.Error) ? "WGSL compilation failed." : sh.Error; return ps; }
        ps.Pipe = GpuFactory.CreateRasterPipeline("PostFX " + gd.Name, sh.Module, "vs_main", "fs_main", PL_Post, null, new[] { TextureFormat.Rgba16float }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);
        if (ps.Pipe == null) ps.Error = "Pipeline creation failed: " + (GpuFactory.LastError ?? "unknown");
        return ps;
    }

    SkyShaderGpu GetSkyShader(string guid, string keywordKey = "")
    {
        if (string.IsNullOrEmpty(guid)) return null;
        string key = guid + "|" + (keywordKey ?? "");
        if (_skyShaders.TryGetValue(key, out var ss)) return ss;
        var gd = AssetDatabase.LoadShaderGraph(guid);
        ss = new SkyShaderGpu { Guid = guid, KeywordKey = keywordKey ?? "", Graph = gd };
        _skyShaders[key] = ss;
        if (gd == null) { ss.Error = "sky shader graph asset not found"; return ss; }
        var kws = string.IsNullOrEmpty(keywordKey) ? null : keywordKey.Split(',');
        var res = ShaderGraphCompiler.CompileSky(gd, ShaderLibrary.GetRaw("SkyGraph") ?? "", kws);
        if (!res.Ok) { ss.Error = res.ErrorText; Debug.LogError($"Sky Shader Graph '{gd.Name}' compile error:\n{ss.Error}"); return ss; }
        string exp = ShaderLibrary.ExpandText(res.Wgsl);
        var sh = GpuFactory.CreateShader("SkyGraph:" + gd.Name, exp);
        ss.Module = sh;
        if (!string.IsNullOrEmpty(sh.Error) || sh.Module == null) { ss.Error = string.IsNullOrEmpty(sh.Error) ? "WGSL compilation failed." : sh.Error; return ss; }
        ss.SkyPipe = GpuFactory.CreateRasterPipeline("SkyGraph " + gd.Name, sh.Module, "vs_main", "fs_main", PL_Skybox, null, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float,
            BlendKind.None, CullMode.None, depthWrite: false, depthTest: true, depthCompare: CompareFunction.LessEqual);
        ss.CapturePipe = GpuFactory.CreateRasterPipeline("SkyGraph Capture " + gd.Name, sh.Module, "vs_capture", "fs_capture", PL_Skybox, null, new[] { TextureFormat.Rgba16float }, null,
            BlendKind.None, CullMode.None, depthWrite: false, depthTest: false);
        if (ss.SkyPipe == null || ss.CapturePipe == null) ss.Error = "Pipeline creation failed: " + (GpuFactory.LastError ?? "unknown");
        return ss;
    }

    public bool IsPostGraphReady(string guid) => !string.IsNullOrEmpty(guid) && _postShaders.TryGetValue(guid + "|", out var ps) && ps.Ready;
    public string GetPostGraphError(string guid) => !string.IsNullOrEmpty(guid) && _postShaders.TryGetValue(guid + "|", out var ps) ? ps.Error : "";
    public bool IsSkyGraphReady(string guid) => !string.IsNullOrEmpty(guid) && _skyShaders.TryGetValue(guid + "|", out var ss) && ss.Ready;
    public string GetSkyGraphError(string guid) => !string.IsNullOrEmpty(guid) && _skyShaders.TryGetValue(guid + "|", out var ss) ? ss.Error : "";

    /// <summary>Renders the sky graph into a 128x64 equirectangular HDR image once (cached per graph GUID) and builds the
    /// SH9 irradiance + reflection mip environment used by IBL, ambient lighting and fog.</summary>
    EnvGpu GetSkyEnvironment(string guid, Vector4 sunDir4, Vector4 sunColor4, float time)
    {
        string key = "skyenv:" + guid;
        if (_envs.TryGetValue(key, out var cached)) return cached;
        var ss = GetSkyShader(guid);
        var env = new EnvGpu();
        _envs[key] = env;
        if (ss == null || !ss.Ready) { env.Error = ss?.Error ?? "sky graph unavailable"; return env; }
        try
        {
            var capFrame = new FrameUniforms
            {
                SunDir = sunDir4, SunColor = sunColor4,
                CameraPos = new Vector4(0, 0, 0, time), Misc = new Vector4(time, 0, 0, 0),
                EnvParams = new Vector4(1f, 0f, 1f, 0f), CameraFwd = new Vector4(0, 0, -1, 0.1f), CameraRight = new Vector4(1, 0, 0, 100f),
            };
            _skyCaptureUbo.WriteStruct(capFrame);
            var bg = new BindGroupBuilder().Buffer(0, _skyCaptureUbo).Texture(1, _dummyEnv).Sampler(2, GpuSamplers.LinearClamp).Build(LFrameSky.Handle, "SkyCapture");
            const int cw = 128, ch = 64;
            var enc = Gpu.Api.DeviceCreateCommandEncoder(Gpu.Device, new CommandEncoderDescriptor());
            var att = new RenderPassColorAttachment { View = _skyCaptureTex.View, DepthSlice = uint.MaxValue, ResolveTarget = null, LoadOp = LoadOp.Clear, StoreOp = StoreOp.Store, ClearValue = new Silk.NET.WebGPU.Color { R = 0, G = 0, B = 0, A = 1 } };
            var rpDesc = new RenderPassDescriptor { Label = Gpu.Utf8("SkyCapture"), ColorAttachmentCount = 1, ColorAttachments = &att };
            var pass = Gpu.Api.CommandEncoderBeginRenderPass(enc, &rpDesc);
            Gpu.Api.RenderPassEncoderSetPipeline(pass, ss.CapturePipe);
            Gpu.Api.RenderPassEncoderSetBindGroup(pass, 0, bg, 0, null);
            Gpu.Api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
            Gpu.Api.RenderPassEncoderEnd(pass); Gpu.Api.RenderPassEncoderRelease(pass);
            ulong rowBytes = cw * 8; // Rgba16float: 1024 bytes per row (already 256-aligned)
            ulong size = rowBytes * ch;
            var rb = GpuUtil.CreateBuffer(BufferUsage.CopyDst | BufferUsage.MapRead, size, "SkyCaptureReadback");
            var src = new ImageCopyTexture { Texture = _skyCaptureTex.Handle, MipLevel = 0, Origin = new Origin3D(), Aspect = TextureAspect.All };
            var dst = new ImageCopyBuffer { Buffer = rb.Handle, Layout = new TextureDataLayout { Offset = 0, BytesPerRow = (uint)rowBytes, RowsPerImage = ch } };
            var ext = new Extent3D { Width = cw, Height = ch, DepthOrArrayLayers = 1 };
            Gpu.Api.CommandEncoderCopyTextureToBuffer(enc, &src, &dst, &ext);
            var cb = Gpu.Api.CommandEncoderFinish(enc, new CommandBufferDescriptor());
            Gpu.Api.QueueSubmit(Gpu.Queue, 1, &cb);
            Gpu.Api.BindGroupRelease(bg);
            Gpu.Api.CommandBufferRelease(cb); Gpu.Api.CommandEncoderRelease(enc);
            byte[] raw = rb.ReadAll();
            rb.Dispose();
            var img = new HdrImage { Width = cw, Height = ch, Rgb = new float[cw * ch * 3] };
            for (int i = 0; i < cw * ch; i++)
            {
                for (int c = 0; c < 3; c++)
                {
                    ushort h = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 8 + c * 2));
                    img.Rgb[i * 3 + c] = (float)BitConverter.UInt16BitsToHalf(h);
                }
            }
            var data = EnvironmentMapData.Build(img);
            if (data == null) { env.Error = "sky capture produced an empty environment"; return env; }
            FillEnvGpu(env, data);
            Debug.Log($"Sky Graph environment captured: {data.Width}x{data.Height} equirect, {data.MipCount} mips, SH00={data.Sh[0]:F2}, Lmax={data.MaxLuminance:F1}");
        }
        catch (Exception ex) { env.Error = ex.Message; Debug.LogError("Sky Graph environment capture failed: " + ex.Message); }
        return env;
    }

    /// <summary>Tests a post / sky graph asset without caching: returns "" when valid, otherwise the compile / pipeline error.</summary>
    string ValidateSpecialGraph(ShaderGraphData graph)
    {
        if (graph.ShaderType == ShaderTypes.Post)
        {
            var res = ShaderGraphCompiler.CompilePost(graph, ShaderLibrary.GetRaw("PostGraph") ?? "");
            if (!res.Ok) return res.ErrorText;
            string exp = ShaderLibrary.ExpandText(res.Wgsl);
            var sh = GpuFactory.CreateShader("ValidatePost:" + graph.Name, exp, logError: false);
            if (!string.IsNullOrEmpty(sh.Error) || sh.Module == null) { string e = string.IsNullOrEmpty(sh.Error) ? "WGSL compilation failed." : sh.Error; if (sh.Module != null) Gpu.Api.ShaderModuleRelease(sh.Module); return e; }
            string err = null;
            if (Initialized)
            {
                var p = GpuFactory.CreateRasterPipeline("Validate Post", sh.Module, "vs_main", "fs_main", PL_Post, null, new[] { TextureFormat.Rgba16float }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false, logError: false);
                if (p == null) err = GpuFactory.LastError ?? "Post pipeline validation failed.";
                else Gpu.Api.RenderPipelineRelease(p);
            }
            Gpu.Api.ShaderModuleRelease(sh.Module);
            return err ?? "";
        }
        if (graph.ShaderType == ShaderTypes.Sky)
        {
            var res = ShaderGraphCompiler.CompileSky(graph, ShaderLibrary.GetRaw("SkyGraph") ?? "");
            if (!res.Ok) return res.ErrorText;
            string exp = ShaderLibrary.ExpandText(res.Wgsl);
            var sh = GpuFactory.CreateShader("ValidateSky:" + graph.Name, exp, logError: false);
            if (!string.IsNullOrEmpty(sh.Error) || sh.Module == null) { string e = string.IsNullOrEmpty(sh.Error) ? "WGSL compilation failed." : sh.Error; if (sh.Module != null) Gpu.Api.ShaderModuleRelease(sh.Module); return e; }
            string err = null;
            if (Initialized)
            {
                var p = GpuFactory.CreateRasterPipeline("Validate Sky", sh.Module, "vs_main", "fs_main", PL_Skybox, null, new[] { TextureFormat.Rgba16float }, TextureFormat.Depth32float, BlendKind.None, CullMode.None, depthWrite: false, depthTest: true, depthCompare: CompareFunction.LessEqual, logError: false);
                if (p == null) err = GpuFactory.LastError ?? "Sky pipeline validation failed.";
                else Gpu.Api.RenderPipelineRelease(p);
                if (err == null)
                {
                    var pc = GpuFactory.CreateRasterPipeline("Validate Sky Capture", sh.Module, "vs_capture", "fs_capture", PL_Skybox, null, new[] { TextureFormat.Rgba16float }, null, BlendKind.None, CullMode.None, depthWrite: false, depthTest: false, logError: false);
                    if (pc == null) err = GpuFactory.LastError ?? "Sky capture pipeline validation failed.";
                    else Gpu.Api.RenderPipelineRelease(pc);
                }
            }
            Gpu.Api.ShaderModuleRelease(sh.Module);
            return err ?? "";
        }
        return "";
    }
}
