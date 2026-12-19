using System.Runtime.InteropServices;
using Silk.NET.WebGPU;
using Orion.Rendering;

namespace Orion.UI;

[StructLayout(LayoutKind.Sequential)]
public struct UIVertex
{
    public Vector2 Pos;
    public Vector2 UV;
    public uint Color;      // RGBA8 (r in low byte)
    public Vector4 Shape;
    public Vector4 Extra;
    public const int SizeInBytes = 52;
}

/// <summary>WebGPU renderer for the UI draw list: single pipeline, batched by texture + scissor rect.</summary>
public sealed unsafe class UIRenderer : IDisposable
{
    public const int WhiteId = 0, FontId = 1;

    sealed class TexSlot
    {
        public string Key; public TextureView* View; public BindGroup* Bg; public int Generation; public bool Occludes;
    }

    GpuBindGroupLayout _layout;
    PipelineLayout* _pl;
    RenderPipeline* _pipe;
    GpuBuffer _ubo;
    GpuBuffer _vb, _ib;
    int _vbCapVerts, _ibCapIndices;
    GpuTexture _white, _fontTex;
    readonly FontAtlas _fonts;
    readonly TextureFormat _targetFormat;
    readonly List<TexSlot> _slots = new();
    readonly Dictionary<string, int> _slotByKey = new();
    int _boundSlot = -1;
    bool _init;

    public UIRenderer(FontAtlas fonts, TextureFormat targetFormat = TextureFormat.Undefined)
    {
        _fonts = fonts;
        _targetFormat = targetFormat == TextureFormat.Undefined ? TextureFormat.Rgba8UnormSrgb : targetFormat;
        Init();
    }

    void Init()
    {
        if (_init) return;
        GpuSamplers.Init();
        var VF = ShaderStage.Vertex | ShaderStage.Fragment;
        _layout = GpuFactory.CreateBindGroupLayout("UI", (0, VF, BglKind.Uniform), (1, ShaderStage.Fragment, BglKind.Texture2D), (2, ShaderStage.Fragment, BglKind.SamplerFiltering));
        _pl = GpuFactory.CreatePipelineLayout(_layout.Handle);
        var sh = ShaderLibrary.Get("UI");
        var vl = GpuUtil.MakeVertexLayout(UIVertex.SizeInBytes, (0, VertexFormat.Float32x2, 0), (1, VertexFormat.Float32x2, 8), (2, VertexFormat.Unorm8x4, 16), (3, VertexFormat.Float32x4, 20), (4, VertexFormat.Float32x4, 36));
        _pipe = GpuFactory.CreateRasterPipeline("UI", sh.Module, "vs_main", "fs_main", _pl, new[] { vl }, new[] { _targetFormat }, null,
            BlendKind.Alpha, CullMode.None, depthWrite: false, depthTest: false);

        _ubo = GpuUtil.CreateBuffer(BufferUsage.Uniform | BufferUsage.CopyDst, 16, "UIUniforms");
        _white = new GpuTexture(1, 1, TextureFormat.Rgba8UnormSrgb, TextureUsage.TextureBinding | TextureUsage.CopyDst, "UIWhite");
        _white.Upload(new byte[] { 255, 255, 255, 255 });
        _fontTex = new GpuTexture(FontAtlas.AtlasSize, FontAtlas.AtlasSize, TextureFormat.R8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, "UIFont");
        _slots.Add(new TexSlot { Key = "__white", View = _white.View, Bg = BuildBg(_white.View) });
        _slots.Add(new TexSlot { Key = "__font", View = _fontTex.View, Bg = BuildBg(_fontTex.View) });
        _slotByKey["__white"] = 0; _slotByKey["__font"] = 1;
        EnsureCapacity(4096, 8192);
        _init = true;
    }

    BindGroup* BuildBg(TextureView* view) => new BindGroupBuilder().Buffer(0, _ubo).Texture(1, view).Sampler(2, GpuSamplers.LinearClamp).Build(_layout.Handle, "UIBg");

    void EnsureCapacity(int verts, int indices)
    {
        if (verts > _vbCapVerts)
        {
            int cap = Math.Max(verts, _vbCapVerts * 2);
            _vb?.Dispose();
            _vb = GpuUtil.CreateBuffer(BufferUsage.Vertex | BufferUsage.CopyDst, (ulong)(cap * UIVertex.SizeInBytes), "UIVB");
            _vbCapVerts = cap;
        }
        if (indices > _ibCapIndices)
        {
            int cap = Math.Max(indices, _ibCapIndices * 2);
            _ib?.Dispose();
            _ib = GpuUtil.CreateBuffer(BufferUsage.Index | BufferUsage.CopyDst, (ulong)(cap * 4), "UIIB");
            _ibCapIndices = cap;
        }
    }

    /// <summary>Registers or updates the texture view bound to a stable id. Returns the texture id used by draw commands.</summary>
    public int SetTexture(string key, TextureView* view)
    {
        if (_slotByKey.TryGetValue(key, out int id))
        {
            var slot = _slots[id];
            if (slot.Bg == null || slot.View != view)
            {
                if (slot.Bg != null) Gpu.Api.BindGroupRelease(slot.Bg);
                slot.View = view;
                slot.Bg = BuildBg(view);
                slot.Generation++;
            }
            return id;
        }
        var ns = new TexSlot { Key = key, View = view, Bg = BuildBg(view), Generation = 1 };
        _slots.Add(ns); _slotByKey[key] = _slots.Count - 1;
        return _slots.Count - 1;
    }

    public int GetTextureId(string key) => _slotByKey.TryGetValue(key, out int id) ? id : -1;

    /// <summary>Generation counter of a texture slot; it changes every time the slot is bound to a new texture view.
    /// Used to detect whether a slot was already re-bound to a fresh texture before deferred cleanup runs.</summary>
    public int TextureGeneration(string key) => key != null && _slotByKey.TryGetValue(key, out int id) ? _slots[id].Generation : 0;

    /// <summary>True when the texture slot with this key currently holds a bind group bound to a live texture view.</summary>
    public bool HasValidTexture(string key) => key != null && _slotByKey.TryGetValue(key, out int id) && _slots[id].Bg != null && _slots[id].View != null;

    /// <summary>Drops the bind group of a texture slot so the next SetTexture() for that key rebuilds it (the slot id stays valid).
    /// Only acts when the slot still has the given generation: if the slot was already re-bound to a fresh texture in the same
    /// frame, the new bind group must be kept. Call only after the frame's UI has been rendered.</summary>
    public void ForgetTexture(string key, int expectedGeneration)
    {
        if (key != null && _slotByKey.TryGetValue(key, out int id))
        {
            var slot = _slots[id];
            if (slot.Generation != expectedGeneration) return;
            if (slot.Bg != null) { Gpu.Api.BindGroupRelease(slot.Bg); slot.Bg = null; }
            slot.View = null;
            slot.Generation++;
        }
    }

    void UploadFontAtlas()
    {
        if (!_fonts.Dirty) return;
        byte[] px = _fonts.Pixels;
        fixed (byte* p = px)
        {
            var dst = new ImageCopyTexture { Texture = _fontTex.Handle, MipLevel = 0, Origin = new Origin3D(), Aspect = TextureAspect.All };
            var layout = new TextureDataLayout { Offset = 0, BytesPerRow = FontAtlas.AtlasSize, RowsPerImage = FontAtlas.AtlasSize };
            var ext = new Extent3D { Width = FontAtlas.AtlasSize, Height = FontAtlas.AtlasSize, DepthOrArrayLayers = 1 };
            Gpu.Api.QueueWriteTexture(Gpu.Queue, &dst, p, (nuint)px.Length, &layout, &ext);
        }
        _fonts.Dirty = false;
    }

    public void Render(UIDrawList dl, TextureView* targetView, int width, int height, Color clearLinear, double time)
    {
        dl.Finish();
        UploadFontAtlas();
        _ubo.WriteStruct(new Vector4(width, height, (float)time, 1f));
        if (dl.Verts.Count > 0)
        {
            EnsureCapacity(dl.Verts.Count, dl.Indices.Count);
            _vb.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(dl.Verts)));
            _ib.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(dl.Indices)));
        }

        var enc = Gpu.Api.DeviceCreateCommandEncoder(Gpu.Device, new CommandEncoderDescriptor());
        var att = new RenderPassColorAttachment
        {
            View = targetView, DepthSlice = uint.MaxValue, LoadOp = LoadOp.Clear, StoreOp = StoreOp.Store,
            ClearValue = new Silk.NET.WebGPU.Color { R = clearLinear.r, G = clearLinear.g, B = clearLinear.b, A = clearLinear.a }
        };
        var rp = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &att };
        var pass = Gpu.Api.CommandEncoderBeginRenderPass(enc, &rp);
        Gpu.Api.RenderPassEncoderSetPipeline(pass, _pipe);
        Gpu.Api.RenderPassEncoderSetVertexBuffer(pass, 0, _vb.Handle, 0, _vb.Size);
        Gpu.Api.RenderPassEncoderSetIndexBuffer(pass, _ib.Handle, IndexFormat.Uint32, 0, _ib.Size);
        _boundSlot = -1;

        foreach (var batch in dl.Batches)
        {
            if (batch.IndexCount <= 0) continue;
            float x0f = MathF.Max(batch.Clip.x, 0f), y0f = MathF.Max(batch.Clip.y, 0f);
            float x1f = MathF.Min(batch.Clip.x + batch.Clip.width, width), y1f = MathF.Min(batch.Clip.y + batch.Clip.height, height);
            if (x1f <= x0f || y1f <= y0f) continue;
            uint x0 = (uint)MathF.Floor(x0f), y0 = (uint)MathF.Floor(y0f);
            uint x1 = (uint)MathF.Ceiling(x1f), y1 = (uint)MathF.Ceiling(y1f);
            if (x1 <= x0 || y1 <= y0) continue;
            Gpu.Api.RenderPassEncoderSetScissorRect(pass, x0, y0, x1 - x0, y1 - y0);
            if (batch.TextureId < 0 || batch.TextureId >= _slots.Count || _slots[batch.TextureId].Bg == null) continue;
            if (batch.TextureId != _boundSlot)
            {
                Gpu.Api.RenderPassEncoderSetBindGroup(pass, 0, _slots[batch.TextureId].Bg, 0, null);
                _boundSlot = batch.TextureId;
            }
            Gpu.Api.RenderPassEncoderDrawIndexed(pass, (uint)batch.IndexCount, 1, (uint)batch.IndexStart, 0, 0);
        }
        Gpu.Api.RenderPassEncoderEnd(pass);
        Gpu.Api.RenderPassEncoderRelease(pass);
        var cb = Gpu.Api.CommandEncoderFinish(enc, new CommandBufferDescriptor());
        Gpu.Api.QueueSubmit(Gpu.Queue, 1, &cb);
        Gpu.Api.CommandBufferRelease(cb);
        Gpu.Api.CommandEncoderRelease(enc);
    }

    public void Dispose()
    {
        foreach (var s in _slots) if (s.Bg != null) Gpu.Api.BindGroupRelease(s.Bg);
        _slots.Clear(); _slotByKey.Clear();
        _vb?.Dispose(); _ib?.Dispose(); _ubo?.Dispose(); _white?.Dispose(); _fontTex?.Dispose();
    }
}
