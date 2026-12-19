using System.Runtime.InteropServices;
using Silk.NET.WebGPU;
using WgpuColor = Silk.NET.WebGPU.Color;
using Orion.Assets;

namespace Orion.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct ThumbFrame
{
    public Matrix4x4 ViewProj;
    public Matrix4x4 Model;
    public Matrix4x4 NormalMat;
    public Vector4 LightDir;
    public Vector4 CamPos;
    public Vector4 BaseColor;
    public Vector4 Pbr;
    public Vector4 Flags;
}

/// <summary>Renders 64x64 GPU preview thumbnails for model/material assets and reads them back to CPU pixels.</summary>
public sealed unsafe class ThumbnailRenderer : IDisposable
{
    public const int Size = 64;
    GpuTexture _color, _depth;
    GpuBuffer _readback;
    GpuBindGroupLayout _lFrame, _lMat;
    PipelineLayout* _pl;
    RenderPipeline* _pipe;
    VertexBufferLayout _meshLayout;
    bool _init;
    MeshData _sphere;

    public void Init()
    {
        if (_init) return;
        GpuSamplers.Init();
        _color = new GpuTexture(Size, Size, TextureFormat.Rgba8UnormSrgb, TextureUsage.RenderAttachment | TextureUsage.CopySrc, "ThumbColor");
        _depth = new GpuTexture(Size, Size, TextureFormat.Depth32float, TextureUsage.RenderAttachment, "ThumbDepth");
        _readback = GpuUtil.CreateBuffer(BufferUsage.CopyDst | BufferUsage.MapRead, Size * Size * 4, "ThumbReadback");
        _lFrame = GpuFactory.CreateBindGroupLayout("ThumbFrame", (0, ShaderStage.Vertex | ShaderStage.Fragment, BglKind.Uniform));
        _lMat = GpuFactory.CreateBindGroupLayout("ThumbMat", (0, ShaderStage.Fragment, BglKind.Uniform), (1, ShaderStage.Fragment, BglKind.Texture2D),
            (2, ShaderStage.Fragment, BglKind.Texture2D), (3, ShaderStage.Fragment, BglKind.Texture2D), (4, ShaderStage.Fragment, BglKind.SamplerFiltering));
        _pl = GpuFactory.CreatePipelineLayout(_lFrame.Handle, _lMat.Handle);
        _meshLayout = GpuUtil.MakeVertexLayout(Vertex.SizeInBytes, (0, VertexFormat.Float32x3, 0), (1, VertexFormat.Float32x3, 12), (2, VertexFormat.Float32x4, 24), (3, VertexFormat.Float32x2, 40));
        var sh = ShaderLibrary.Get("Thumb");
        _pipe = GpuFactory.CreateRasterPipeline("Thumb", sh.Module, "vs_main", "fs_main", _pl, new[] { _meshLayout }, new[] { TextureFormat.Rgba8UnormSrgb }, TextureFormat.Depth32float,
            BlendKind.None, CullMode.Back, depthWrite: true, depthTest: true, depthCompare: CompareFunction.Less);
        _sphere = MeshData.CreateSphere(0.5f, 40, 20);
        _init = true;
    }

    public byte[] RenderMesh(MeshData mesh, MaterialData mat, bool useTextures = true)
    {
        if (!_init) Init();
        if (mesh == null || mesh.Vertices.Length == 0) return null;
        Bounds b = mesh.Bounds;
        float radius = MathF.Max(0.001f, b.extents.magnitude);
        Vector3 center = b.center;
        float fov = 32f * Mathf.Deg2Rad;
        float dist = radius / MathF.Sin(fov * 0.5f) * 1.02f;
        Vector3 dir = new Vector3(0.55f, 0.42f, 0.72f).normalized;
        Matrix4x4 view = Matrix4x4.LookAt(center + dir * dist, center, Vector3.up);
        Matrix4x4 proj = Matrix4x4.Perspective(fov, 1f, MathF.Max(0.01f, dist - radius * 2f), dist + radius * 2f);
        return RenderInternal(mesh, mat, proj * view, Matrix4x4.identity, Vector3.zero, radius, useTextures);
    }

    public byte[] RenderMaterial(MaterialData mat, MeshData mesh = null)
    {
        if (!_init) Init();
        mesh ??= _sphere;
        float radius = 1f;
        float fov = 30f * Mathf.Deg2Rad;
        float dist = 0.5f / MathF.Sin(fov * 0.5f) * 1.06f;
        Vector3 dir = new Vector3(0.45f, 0.4f, 0.8f).normalized;
        Matrix4x4 view = Matrix4x4.LookAt(dir * dist, Vector3.zero, Vector3.up);
        Matrix4x4 proj = Matrix4x4.Perspective(fov, 1f, 0.05f, 20f);
        return RenderInternal(mesh, mat, proj * view, Matrix4x4.identity, Vector3.zero, radius, true);
    }

    byte[] RenderInternal(MeshData mesh, MaterialData mat, Matrix4x4 viewProj, Matrix4x4 model, Vector3 pad, float radius, bool useTextures)
    {
        mat ??= new MaterialData();
        var vb = GpuUtil.CreateBuffer(BufferUsage.Vertex | BufferUsage.CopyDst, (ulong)(mesh.Vertices.Length * Vertex.SizeInBytes));
        vb.Write(mesh.Vertices);
        var ib = GpuUtil.CreateBuffer(BufferUsage.Index | BufferUsage.CopyDst, (ulong)Math.Max(4, mesh.Indices.Length * 4));
        ib.Write(mesh.Indices);

        var frame = new ThumbFrame
        {
            ViewProj = viewProj, Model = model, NormalMat = model,
            LightDir = new Vector4(0.42f, 0.72f, 0.55f, 2.9f),
            CamPos = new Vector4(0, 0, 0, 0.62f),
            BaseColor = new Vector4(mat.AlbedoColor.r, mat.AlbedoColor.g, mat.AlbedoColor.b, mat.AlbedoColor.a),
            Pbr = new Vector4(mat.Metallic, Mathf.Clamp01(1f - mat.Smoothness), mat.NormalScale, mat.OcclusionStrength),
            Flags = new Vector4(string.IsNullOrEmpty(mat.NormalMap) ? 0 : 1, string.IsNullOrEmpty(mat.OrmMap) ? 0 : 1, 0, 0)
        };
        var fbuf = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 288, "ThumbFrame");
        fbuf.WriteStruct(frame);

        var mu = new MaterialUniforms
        {
            BaseColor = new Vector4(mat.AlbedoColor.linearRgb, mat.AlbedoColor.a),
            Emission = new Vector4(mat.EmissionColor.linearRgb, mat.EmissionIntensity),
            Pbr = new Vector4(mat.Metallic, Mathf.Clamp01(1f - mat.Smoothness), mat.NormalScale, mat.OcclusionStrength),
            UvParams = new Vector4(mat.Tiling.x, mat.Tiling.y, mat.Offset.x, mat.Offset.y),
            Flags = new Vector4(string.IsNullOrEmpty(mat.NormalMap) ? 0 : 1, string.IsNullOrEmpty(mat.OrmMap) ? 0 : 1, 0, 0)
        };
        var mbuf = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 96, "ThumbMat");
        mbuf.WriteStruct(mu);

        var albedo = LoadTex(mat.AlbedoMap, useTextures, true);
        var normal = LoadTex(mat.NormalMap, useTextures, false);
        var orm = LoadTex(mat.OrmMap, useTextures, false);

        var bg = new BindGroupBuilder().Buffer(0, fbuf).Build(_lFrame.Handle, "ThumbFrame");
        var mbg = new BindGroupBuilder().Buffer(0, mbuf).Texture(1, albedo).Texture(2, normal).Texture(3, orm).Sampler(4, GpuSamplers.LinearRepeat).Build(_lMat.Handle, "ThumbMat");

        var enc = Gpu.Api.DeviceCreateCommandEncoder(Gpu.Device, new CommandEncoderDescriptor());
        var att = new RenderPassColorAttachment { View = _color.View, DepthSlice = uint.MaxValue, LoadOp = LoadOp.Clear, StoreOp = StoreOp.Store, ClearValue = new WgpuColor { R = 0.105, G = 0.118, B = 0.14, A = 1.0 } };
        var depthAtt = new RenderPassDepthStencilAttachment { View = _depth.View, DepthLoadOp = LoadOp.Clear, DepthStoreOp = StoreOp.Discard, DepthClearValue = 1f, StencilLoadOp = LoadOp.Clear, StencilStoreOp = StoreOp.Discard, StencilReadOnly = true };
        var rp = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &att, DepthStencilAttachment = &depthAtt };
        var pass = Gpu.Api.CommandEncoderBeginRenderPass(enc, &rp);
        Gpu.Api.RenderPassEncoderSetPipeline(pass, _pipe);
        Gpu.Api.RenderPassEncoderSetBindGroup(pass, 0, bg, 0, null);
        Gpu.Api.RenderPassEncoderSetBindGroup(pass, 1, mbg, 0, null);
        Gpu.Api.RenderPassEncoderSetVertexBuffer(pass, 0, vb.Handle, 0, vb.Size);
        Gpu.Api.RenderPassEncoderSetIndexBuffer(pass, ib.Handle, IndexFormat.Uint32, 0, (ulong)mesh.Indices.Length * 4);
        Gpu.Api.RenderPassEncoderDrawIndexed(pass, (uint)mesh.Indices.Length, 1, 0, 0, 0);
        Gpu.Api.RenderPassEncoderEnd(pass);
        Gpu.Api.RenderPassEncoderRelease(pass);

        var src = new ImageCopyTexture { Texture = _color.Handle, MipLevel = 0, Origin = new Origin3D(), Aspect = TextureAspect.All };
        var dst = new ImageCopyBuffer { Buffer = _readback.Handle, Layout = new TextureDataLayout { Offset = 0, BytesPerRow = Size * 4, RowsPerImage = Size } };
        var ext = new Extent3D { Width = Size, Height = Size, DepthOrArrayLayers = 1 };
        Gpu.Api.CommandEncoderCopyTextureToBuffer(enc, &src, &dst, &ext);
        var cb = Gpu.Api.CommandEncoderFinish(enc, new CommandBufferDescriptor());
        Gpu.Api.QueueSubmit(Gpu.Queue, 1, &cb);
        Gpu.Api.CommandBufferRelease(cb);
        Gpu.Api.CommandEncoderRelease(enc);

        byte[] pixels = _readback.ReadAll();
        Gpu.Api.BindGroupRelease(bg); Gpu.Api.BindGroupRelease(mbg);
        fbuf.Dispose(); mbuf.Dispose(); vb.Dispose(); ib.Dispose();
        if (!useTextures) { }
        return pixels;
    }

    GpuTexture LoadTex(string guid, bool useTextures, bool srgb)
    {
        if (useTextures && !string.IsNullOrEmpty(guid))
        {
            var data = AssetDatabase.LoadTexture(guid);
            if (data != null)
            {
                var t = new GpuTexture(data.Width, data.Height, srgb ? TextureFormat.Rgba8UnormSrgb : TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, data.Name);
                t.Upload(data.Rgba);
                _owned.Add(t);
                return t;
            }
        }
        if (srgb) return GetSolid(_whiteSrgb, 255, 255, 255, 255);
        return guid.Length == 0 ? GetSolid(_flatNormal, 128, 128, 255, 255) : GetSolid(_whiteOrm, 255, 255, 255, 255);
    }
    GpuTexture _whiteSrgb, _flatNormal, _whiteOrm;
    readonly List<GpuTexture> _owned = new();
    GpuTexture GetSolid(GpuTexture cached, byte r, byte g, byte b, byte a)
    {
        if (cached != null) return cached;
        var t = new GpuTexture(1, 1, TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, "Solid");
        t.Upload(new byte[] { r, g, b, a });
        if (r == 255 && g == 255 && b == 255) _whiteSrgb = t; else if (r == 128) _flatNormal = t; else _whiteOrm = t;
        return t;
    }

    public void Dispose()
    {
        foreach (var t in _owned) t.Dispose();
        _owned.Clear();
    }
}
