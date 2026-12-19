using System.Runtime.InteropServices;
using Silk.NET.WebGPU;
using Orion.Assets;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace Orion.Rendering;

public static unsafe class GpuUtil
{
    public static GpuBuffer CreateBuffer(BufferUsage usage, ulong size, string name = null)
    {
        var desc = new BufferDescriptor { Usage = usage, Size = Math.Max(4, AlignUp(size, 4)), MappedAtCreation = false };
        var b = Gpu.Api.DeviceCreateBuffer(Gpu.Device, &desc);
        if (b == null) throw new Exception("DeviceCreateBuffer failed: " + name);
        return new GpuBuffer { Handle = b, Size = desc.Size, Usage = usage, Name = name };
    }

    public static ulong AlignUp(ulong v, ulong alignment) => (v + alignment - 1) / alignment * alignment;
    public static uint AlignUp(uint v, uint alignment) => (v + alignment - 1) / alignment * alignment;

    public static VertexBufferLayout VertexLayout(ulong stride, params (uint location, VertexFormat fmt, ulong offset)[] attrs)
    {
        var arr = new VertexAttribute[attrs.Length];
        for (int i = 0; i < attrs.Length; i++) arr[i] = new VertexAttribute { ShaderLocation = attrs[i].location, Format = attrs[i].fmt, Offset = attrs[i].offset };
        // Array must stay alive: caller copies via Marshal into unmanaged memory
        return new VertexBufferLayout { ArrayStride = stride, StepMode = VertexStepMode.Vertex, AttributeCount = (nuint)attrs.Length, Attributes = (VertexAttribute*)Marshal.UnsafeAddrOfPinnedArrayElement(arr, 0) };
    }

    /// <summary>Creates a vertex buffer layout with attributes stored in unmanaged memory (valid for the process lifetime).</summary>
    public static VertexBufferLayout MakeVertexLayout(ulong stride, params (uint location, VertexFormat fmt, ulong offset)[] attrs)
    {
        int size = Marshal.SizeOf<VertexAttribute>();
        IntPtr mem = Marshal.AllocHGlobal(size * attrs.Length);
        for (int i = 0; i < attrs.Length; i++)
        {
            var a = new VertexAttribute { ShaderLocation = attrs[i].location, Format = attrs[i].fmt, Offset = attrs[i].offset };
            Marshal.StructureToPtr(a, mem + i * size, false);
        }
        return new VertexBufferLayout { ArrayStride = stride, StepMode = VertexStepMode.Vertex, AttributeCount = (nuint)attrs.Length, Attributes = (VertexAttribute*)mem };
    }

    public static byte* PinUtf8(string s, out IntPtr handle)
    {
        handle = Marshal.StringToCoTaskMemUTF8(s);
        return (byte*)handle;
    }
}

public sealed unsafe class GpuBuffer : IDisposable
{
    public Buffer* Handle;
    public ulong Size;
    public BufferUsage Usage;
    public string Name;

    public void Write(byte[] data, int byteOffset = 0, int byteCount = -1, ulong dstOffset = 0)
    {
        if (byteCount < 0) byteCount = data.Length - byteOffset;
        fixed (byte* p = data) Gpu.Api.QueueWriteBuffer(Gpu.Queue, Handle, dstOffset, p + byteOffset, (nuint)byteCount);
    }

    public void Write(ReadOnlySpan<byte> data, ulong dstOffset = 0)
    {
        fixed (byte* p = data) Gpu.Api.QueueWriteBuffer(Gpu.Queue, Handle, dstOffset, p, (nuint)data.Length);
    }

    public void Write<T>(T[] data, int startIndex = 0, int count = -1, ulong dstOffset = 0) where T : unmanaged
    {
        if (count < 0) count = data.Length - startIndex;
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(data.AsSpan(startIndex, count));
        Write(bytes, dstOffset);
    }

    public void WriteStruct<T>(T value, ulong dstOffset = 0) where T : unmanaged
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1));
        Write(bytes, dstOffset);
    }

    public byte[] ReadAll()
    {
        ulong size = Size;
        int status = -1;
        var cb = new PfnBufferMapCallback((st, ud) => status = (int)st);
        Gpu.Api.BufferMapAsync(Handle, MapMode.Read, 0, (nuint)size, cb, null);
        for (int i = 0; i < 2000 && status < 0; i++) { Gpu.Poll(); Thread.Sleep(0); }
        if (status != 0) throw new Exception($"Buffer readback failed (status {status})");
        byte[] result = new byte[size];
        void* p = Gpu.Api.BufferGetMappedRange(Handle, 0, (nuint)size);
        Marshal.Copy((IntPtr)p, result, 0, (int)size);
        Gpu.Api.BufferUnmap(Handle);
        return result;
    }

    public void Dispose()
    {
        if (Handle != null) { Gpu.Api.BufferDestroy(Handle); Gpu.Api.BufferRelease(Handle); Handle = null; }
    }
}

public sealed unsafe class GpuTexture : IDisposable
{
    public Texture* Handle;
    public TextureView* View;
    public TextureFormat Format;
    public int Width, Height, Layers, Mips, SampleCount;
    public TextureUsage Usage;
    public TextureViewDimension ViewDim;
    public string Name;

    public GpuTexture(int width, int height, TextureFormat format, TextureUsage usage, string name = null, int mips = 1, int layers = 1,
        TextureViewDimension viewDim = TextureViewDimension.Dimension2D, TextureDimension dim = TextureDimension.Dimension2D, int sampleCount = 1, int depth = 1)
    {
        Width = Math.Max(1, width); Height = Math.Max(1, height); Format = format; Usage = usage; Name = name; Mips = mips; Layers = layers; ViewDim = viewDim; SampleCount = sampleCount;
        var desc = new TextureDescriptor
        {
            Usage = usage, Dimension = dim, Size = new Extent3D { Width = (uint)Width, Height = (uint)Height, DepthOrArrayLayers = (uint)(dim == TextureDimension.Dimension3D ? depth : layers) },
            Format = format, MipLevelCount = (uint)mips, SampleCount = (uint)sampleCount
        };
        Handle = Gpu.Api.DeviceCreateTexture(Gpu.Device, &desc);
        if (Handle == null) throw new Exception($"DeviceCreateTexture failed: {name} {Width}x{Height} {format} usage {usage}");
        Gpu.LiveTextures++;
        Gpu.LiveTextureBytes += EstimateTextureBytes(Width, Height, format, mips, layers, sampleCount, depth);
        var vd = new TextureViewDescriptor
        {
            Format = format, Dimension = viewDim, BaseMipLevel = 0, MipLevelCount = (uint)mips, BaseArrayLayer = 0,
            ArrayLayerCount = (uint)(viewDim is TextureViewDimension.Dimension2D or TextureViewDimension.DimensionCube ? 1 : layers), Aspect = TextureAspect.All
        };
        if (dim == TextureDimension.Dimension3D) vd.ArrayLayerCount = 1;
        View = Gpu.Api.TextureCreateView(Handle, &vd);
        if (View == null) throw new Exception($"TextureCreateView failed: {name}");
    }

    /// <summary>True for block-compressed (BC) texture formats (4x4 texel blocks).</summary>
    public static bool IsBlockCompressed(TextureFormat f) => f is TextureFormat.BC1RgbaUnorm or TextureFormat.BC1RgbaUnormSrgb
        or TextureFormat.BC3RgbaUnorm or TextureFormat.BC3RgbaUnormSrgb or TextureFormat.BC4RUnorm or TextureFormat.BC5RGUnorm
        or TextureFormat.BC7RgbaUnorm or TextureFormat.BC7RgbaUnormSrgb;
    /// <summary>Bytes per 4x4 block of a BC format (8 for BC1/BC4, 16 for BC3/BC5/BC7).</summary>
    public static int BlockBytes(TextureFormat f) => f switch
    {
        TextureFormat.BC1RgbaUnorm or TextureFormat.BC1RgbaUnormSrgb or TextureFormat.BC4RUnorm => 8,
        TextureFormat.BC3RgbaUnorm or TextureFormat.BC3RgbaUnormSrgb or TextureFormat.BC5RGUnorm or TextureFormat.BC7RgbaUnorm or TextureFormat.BC7RgbaUnormSrgb => 16,
        _ => 0
    };

    static long EstimateTextureBytes(int w, int h, TextureFormat f, int mips, int layers, int samples, int depth)
    {
        long bytes = 0; int mw = w, mh = h;
        int block = BlockBytes(f);
        if (block > 0)
        {
            for (int m = 0; m < Math.Max(1, mips); m++)
            {
                bytes += (long)Math.Max(1, (mw + 3) / 4) * Math.Max(1, (mh + 3) / 4) * block;
                mw = Math.Max(1, mw / 2); mh = Math.Max(1, mh / 2);
            }
        }
        else
        {
            int bpp = f switch
            {
                TextureFormat.R8Unorm => 1, TextureFormat.R16float => 2,
                TextureFormat.Rgba16float or TextureFormat.Rgba32float => 8, _ => 4
            };
            for (int m = 0; m < Math.Max(1, mips); m++) { bytes += (long)mw * mh * bpp; mw = Math.Max(1, mw / 2); mh = Math.Max(1, mh / 2); }
        }
        return bytes * Math.Max(1, layers) * Math.Max(1, samples) * (depth <= 1 ? 1 : 1);
    }

    public void Upload(byte[] rgba, int mipLevel = 0, int arrayLayer = 0, int width = -1, int height = -1)
    {
        if (width < 0) width = Width; if (height < 0) height = Height;
        fixed (byte* p = rgba)
        {
            var dst = new ImageCopyTexture { Texture = Handle, MipLevel = (uint)mipLevel, Origin = new Origin3D { X = 0, Y = 0, Z = (uint)arrayLayer }, Aspect = TextureAspect.All };
            var layout = new TextureDataLayout { Offset = 0, BytesPerRow = (uint)(width * 4), RowsPerImage = (uint)height };
            var ext = new Extent3D { Width = (uint)width, Height = (uint)height, DepthOrArrayLayers = 1 };
            Gpu.Api.QueueWriteTexture(Gpu.Queue, &dst, p, (nuint)rgba.Length, &layout, &ext);
        }
    }

    /// <summary>Uploads tightly packed raw bytes for one mip level (e.g. RGBA16F: 8 bytes per texel).</summary>
    public void UploadRaw(byte[] data, int mipLevel, int width, int height, int bytesPerPixel, int arrayLayer = 0)
    {
        fixed (byte* p = data)
        {
            var dst = new ImageCopyTexture { Texture = Handle, MipLevel = (uint)mipLevel, Origin = new Origin3D { X = 0, Y = 0, Z = (uint)arrayLayer }, Aspect = TextureAspect.All };
            var layout = new TextureDataLayout { Offset = 0, BytesPerRow = (uint)(width * bytesPerPixel), RowsPerImage = (uint)height };
            var ext = new Extent3D { Width = (uint)width, Height = (uint)height, DepthOrArrayLayers = 1 };
            Gpu.Api.QueueWriteTexture(Gpu.Queue, &dst, p, (nuint)data.Length, &layout, &ext);
        }
    }

    /// <summary>Uploads 4x4 block data (BC compressed) for one mip level.</summary>
    public void UploadCompressed(byte[] blocks, int mipLevel, int width, int height, int blockBytes)
    {
        int blocksX = Math.Max(1, (width + 3) / 4), blocksY = Math.Max(1, (height + 3) / 4);
        fixed (byte* p = blocks)
        {
            var dst = new ImageCopyTexture { Texture = Handle, MipLevel = (uint)mipLevel, Origin = new Origin3D { X = 0, Y = 0, Z = 0 }, Aspect = TextureAspect.All };
            var layout = new TextureDataLayout { Offset = 0, BytesPerRow = (uint)(blocksX * blockBytes), RowsPerImage = (uint)blocksY };
            var ext = new Extent3D { Width = (uint)width, Height = (uint)height, DepthOrArrayLayers = 1 };
            Gpu.Api.QueueWriteTexture(Gpu.Queue, &dst, p, (nuint)blocks.Length, &layout, &ext);
        }
    }

    public static GpuTexture FromTextureData(Texture2DData data, bool srgb = true, bool repeat = false)
    {
        var tex = new GpuTexture(data.Width, data.Height, srgb ? TextureFormat.Rgba8UnormSrgb : TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, data.Name);
        tex.Upload(data.Rgba);
        return tex;
    }

    public void Dispose()
    {
        if (Handle != null)
        {
            Gpu.LiveTextures--;
            Gpu.LiveTextureBytes -= EstimateTextureBytes(Width, Height, Format, Mips, Layers, SampleCount, 1);
        }
        if (View != null) { Gpu.Api.TextureViewRelease(View); View = null; }
        if (Handle != null) { Gpu.Api.TextureDestroy(Handle); Gpu.Api.TextureRelease(Handle); Handle = null; }
    }
}

/// <summary>Common samplers created once.</summary>
public static unsafe class GpuSamplers
{
    public static Sampler* LinearClamp, LinearRepeat, NearestClamp, ShadowCompare, AnisoRepeat;

    static Sampler* Create(AddressMode u, AddressMode v, AddressMode w, FilterMode mag, FilterMode min, MipmapFilterMode mip, CompareFunction cmp, ushort aniso = 1, float lodMax = 32f)
    {
        var desc = new SamplerDescriptor
        {
            AddressModeU = u, AddressModeV = v, AddressModeW = w, MagFilter = mag, MinFilter = min, MipmapFilter = mip,
            LodMinClamp = 0f, LodMaxClamp = lodMax, Compare = cmp, MaxAnisotropy = aniso
        };
        return Gpu.Api.DeviceCreateSampler(Gpu.Device, &desc);
    }

    static readonly Dictionary<string, IntPtr> s_Cache = new();

    /// <summary>WebGPU validation only allows maxAnisotropy &gt; 1 when mag, min and mipmap filters are ALL linear —
    /// i.e. only Trilinear textures can use anisotropic filtering (Point and Bilinear must use 1).</summary>
    static int EffectiveAniso(TextureFilterMode filter, int aniso) => filter == TextureFilterMode.Trilinear ? Math.Clamp(aniso, 1, 16) : 1;

    /// <summary>Cache key of a sampler combination (wrap / filter / effective anisotropy) — used in material hashes.</summary>
    public static string KeyOf(TextureWrapMode wrap, TextureFilterMode filter, int aniso) => $"{(int)wrap}|{(int)filter}|{EffectiveAniso(filter, aniso)}";

    /// <summary>Returns (creating on demand) the sampler matching a texture's import settings.</summary>
    public static Sampler* Get(TextureWrapMode wrap, TextureFilterMode filter, int aniso)
    {
        Init();
        string key = KeyOf(wrap, filter, aniso);
        if (s_Cache.TryGetValue(key, out var sp)) return (Sampler*)sp;
        AddressMode am = wrap switch { TextureWrapMode.Clamp => AddressMode.ClampToEdge, TextureWrapMode.Mirror => AddressMode.MirrorRepeat, _ => AddressMode.Repeat };
        bool point = filter == TextureFilterMode.Point;
        FilterMode fm = point ? FilterMode.Nearest : FilterMode.Linear;
        MipmapFilterMode mm = filter == TextureFilterMode.Trilinear ? MipmapFilterMode.Linear : MipmapFilterMode.Nearest;
        // IMPORTANT: passing maxAnisotropy > 1 together with a nearest mipmap filter (Bilinear) fails createSampler
        // validation; the invalid sampler then poisons the material bind group and the whole PBR pass stops drawing.
        ushort a = (ushort)EffectiveAniso(filter, aniso);
        var s = Create(am, am, am, fm, fm, mm, CompareFunction.Undefined, a);
        if (s == null)
        {
            Debug.LogWarning($"Sampler creation failed (wrap={wrap}, filter={filter}, aniso={a}); retrying without anisotropy");
            s = Create(am, am, am, fm, fm, mm, CompareFunction.Undefined, 1);
        }
        s_Cache[key] = (IntPtr)s;
        return s;
    }

    public static void Init()
    {
        if (LinearClamp != null) return;
        LinearClamp = Create(AddressMode.ClampToEdge, AddressMode.ClampToEdge, AddressMode.ClampToEdge, FilterMode.Linear, FilterMode.Linear, MipmapFilterMode.Linear, CompareFunction.Undefined);
        LinearRepeat = Create(AddressMode.Repeat, AddressMode.Repeat, AddressMode.Repeat, FilterMode.Linear, FilterMode.Linear, MipmapFilterMode.Linear, CompareFunction.Undefined);
        NearestClamp = Create(AddressMode.ClampToEdge, AddressMode.ClampToEdge, AddressMode.ClampToEdge, FilterMode.Nearest, FilterMode.Nearest, MipmapFilterMode.Nearest, CompareFunction.Undefined);
        ShadowCompare = Create(AddressMode.ClampToEdge, AddressMode.ClampToEdge, AddressMode.ClampToEdge, FilterMode.Linear, FilterMode.Linear, MipmapFilterMode.Nearest, CompareFunction.LessEqual);
        AnisoRepeat = Create(AddressMode.Repeat, AddressMode.Repeat, AddressMode.Repeat, FilterMode.Linear, FilterMode.Linear, MipmapFilterMode.Linear, CompareFunction.Undefined, 8, 16f);
    }
}

public sealed unsafe class GpuShader
{
    public ShaderModule* Module;
    public string Name;
    /// <summary>WGSL validation error reported by the device, or null when compilation succeeded.</summary>
    public string Error;
}

public enum BglKind
{
    Uniform, UniformDynamic, StorageRO, StorageRW,
    Texture2D, Texture2DArray, TextureCube, TextureDepth2D, TextureDepth2DArray,
    SamplerFiltering, SamplerNonFiltering, SamplerComparison, StorageTexture2D
}

public sealed unsafe class GpuBindGroupLayout
{
    public BindGroupLayout* Handle;
    public BindGroupLayout* Ptr => Handle;
}

public static unsafe class GpuFactory
{
    /// <summary>Last WGSL / pipeline validation error captured by the factory (null when the last creation succeeded).</summary>
    public static string LastError;

    public static GpuShader CreateShader(string name, string wgsl, bool logError = true)
    {
        var codeBytes = System.Text.Encoding.UTF8.GetBytes(wgsl + "\0");
        ShaderModule* module = null;
        string error = null;
        fixed (byte* codePtr = codeBytes)
        {
            var wgslDesc = new ShaderModuleWGSLDescriptor { Chain = new ChainedStruct { SType = SType.ShaderModuleWgslDescriptor }, Code = codePtr };
            var desc = new ShaderModuleDescriptor { NextInChain = &wgslDesc.Chain };
            Gpu.PushErrorScope();
            module = Gpu.Api.DeviceCreateShaderModule(Gpu.Device, &desc);
            error = Gpu.PopErrorScope();
            LastError = error;
            if (error != null && logError) Debug.LogError($"Shader '{name}' compile error:\n{error}");
        }
        return new GpuShader { Module = module, Name = name, Error = error ?? (module == null ? "Shader module creation failed" : null) };
    }

    public static GpuBindGroupLayout CreateBindGroupLayout(string name, params (uint binding, ShaderStage vis, BglKind kind)[] entries)
    {
        var arr = new BindGroupLayoutEntry[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            var e = new BindGroupLayoutEntry { Binding = entries[i].binding, Visibility = entries[i].vis };
            switch (entries[i].kind)
            {
                case BglKind.Uniform: e.Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform, HasDynamicOffset = false, MinBindingSize = 0 }; break;
                case BglKind.UniformDynamic: e.Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform, HasDynamicOffset = true, MinBindingSize = 0 }; break;
                case BglKind.StorageRO: e.Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage, HasDynamicOffset = false, MinBindingSize = 0 }; break;
                case BglKind.StorageRW: e.Buffer = new BufferBindingLayout { Type = BufferBindingType.Storage, HasDynamicOffset = false, MinBindingSize = 0 }; break;
                case BglKind.Texture2D: e.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Float, ViewDimension = TextureViewDimension.Dimension2D, Multisampled = false }; break;
                case BglKind.Texture2DArray: e.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Float, ViewDimension = TextureViewDimension.Dimension2DArray, Multisampled = false }; break;
                case BglKind.TextureCube: e.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Float, ViewDimension = TextureViewDimension.DimensionCube, Multisampled = false }; break;
                case BglKind.TextureDepth2D: e.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Depth, ViewDimension = TextureViewDimension.Dimension2D, Multisampled = false }; break;
                case BglKind.TextureDepth2DArray: e.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Depth, ViewDimension = TextureViewDimension.Dimension2DArray, Multisampled = false }; break;
                case BglKind.SamplerFiltering: e.Sampler = new SamplerBindingLayout { Type = SamplerBindingType.Filtering }; break;
                case BglKind.SamplerNonFiltering: e.Sampler = new SamplerBindingLayout { Type = SamplerBindingType.NonFiltering }; break;
                case BglKind.SamplerComparison: e.Sampler = new SamplerBindingLayout { Type = SamplerBindingType.Comparison }; break;
                case BglKind.StorageTexture2D: e.StorageTexture = new StorageTextureBindingLayout { Access = StorageTextureAccess.WriteOnly, Format = TextureFormat.Rgba16float, ViewDimension = TextureViewDimension.Dimension2D }; break;
            }
            arr[i] = e;
        }
        fixed (BindGroupLayoutEntry* p = arr)
        {
            var desc = new BindGroupLayoutDescriptor { EntryCount = (nuint)arr.Length, Entries = p };
            var bgl = Gpu.Api.DeviceCreateBindGroupLayout(Gpu.Device, &desc);
            if (bgl == null) throw new Exception("DeviceCreateBindGroupLayout failed: " + name);
            return new GpuBindGroupLayout { Handle = bgl };
        }
    }

    public static PipelineLayout* CreatePipelineLayout(params BindGroupLayout*[] layouts)
    {
        // The array pointer is consumed immediately by wgpu (copied), so a stack array is fine.
        var arr = new BindGroupLayout*[layouts.Length];
        for (int i = 0; i < layouts.Length; i++) arr[i] = layouts[i];
        fixed (BindGroupLayout** p = arr)
        {
            var desc = new PipelineLayoutDescriptor { BindGroupLayoutCount = (nuint)arr.Length, BindGroupLayouts = p };
            var pl = Gpu.Api.DeviceCreatePipelineLayout(Gpu.Device, &desc);
            if (pl == null) throw new Exception("DeviceCreatePipelineLayout failed");
            return pl;
        }
    }

    public static RenderPipeline* CreateRasterPipeline(string label, ShaderModule* module, string vs, string fs, PipelineLayout* layout,
        VertexBufferLayout[] vbs, TextureFormat[] targets, TextureFormat? depthFormat,
        BlendKind blend = BlendKind.None, CullMode cull = CullMode.Back, bool depthWrite = true, bool depthTest = true,
        CompareFunction depthCompare = CompareFunction.Less, bool depthBias = false, float biasSlope = 1.5f, int biasConst = 0,
        PrimitiveTopology topology = PrimitiveTopology.TriangleList, int sampleCount = 1, ColorWriteMask writeMask = ColorWriteMask.All, bool logError = true,
        bool keepFragmentWithNoTargets = false)
    {
        IntPtr vsPtr = Marshal.StringToCoTaskMemUTF8(vs), fsPtr = Marshal.StringToCoTaskMemUTF8(fs);
        var vertexState = new VertexState { Module = module, EntryPoint = (byte*)vsPtr, BufferCount = (nuint)(vbs?.Length ?? 0), Buffers = null };
        var vbsPinned = vbs;
        fixed (VertexBufferLayout* vbp = vbsPinned) vertexState.Buffers = vbp;

        var targetArr = new ColorTargetState[targets.Length];
        BlendState blendState = default;
        bool hasBlend = blend != BlendKind.None;
        if (hasBlend)
        {
            blendState = blend switch
            {
                BlendKind.Alpha => new BlendState
                {
                    Color = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.SrcAlpha, DstFactor = BlendFactor.OneMinusSrcAlpha },
                    Alpha = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha }
                },
                BlendKind.Additive => new BlendState
                {
                    Color = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One },
                    Alpha = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One }
                },
                BlendKind.Premultiplied => new BlendState
                {
                    Color = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha },
                    Alpha = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha }
                },
                BlendKind.Multiply => new BlendState
                {
                    Color = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.Dst, DstFactor = BlendFactor.Zero },
                    Alpha = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.Dst, DstFactor = BlendFactor.Zero }
                },
                BlendKind.Subtract => new BlendState
                {
                    // dst - src (Godot blend_sub): reverse subtract with both factors = one
                    Color = new BlendComponent { Operation = BlendOperation.ReverseSubtract, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One },
                    Alpha = new BlendComponent { Operation = BlendOperation.ReverseSubtract, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One }
                },
                _ => default
            };
        }
        for (int i = 0; i < targets.Length; i++)
            targetArr[i] = new ColorTargetState { Format = targets[i], Blend = hasBlend ? &blendState : null, WriteMask = writeMask };

        FragmentState fragState = default;
        fixed (ColorTargetState* tp = targetArr)
        {
            fragState = new FragmentState { Module = module, EntryPoint = (byte*)fsPtr, TargetCount = (nuint)targetArr.Length, Targets = tp };
        }

        DepthStencilState dsState = default;
        DepthStencilState* dsPtr = null;
        if (depthFormat.HasValue)
        {
            dsState = new DepthStencilState
            {
                Format = depthFormat.Value, DepthWriteEnabled = depthWrite, DepthCompare = depthTest ? depthCompare : CompareFunction.Always,
                DepthBias = depthBias ? biasConst : 0, DepthBiasSlopeScale = depthBias ? biasSlope : 0f, DepthBiasClamp = 0f,
                StencilFront = new StencilFaceState { Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep, PassOp = StencilOperation.Keep },
                StencilBack = new StencilFaceState { Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep, PassOp = StencilOperation.Keep },
                StencilReadMask = 0xFFFFFFFF, StencilWriteMask = 0xFFFFFFFF
            };
            dsPtr = &dsState;
        }

        var desc = new RenderPipelineDescriptor
        {
            Label = Gpu.Utf8(label),
            Layout = layout,
            Vertex = vertexState,
            Primitive = new PrimitiveState { Topology = topology, FrontFace = FrontFace.CW, CullMode = cull, StripIndexFormat = IndexFormat.Undefined },
            DepthStencil = dsPtr,
            Multisample = new MultisampleState { Count = (uint)sampleCount, Mask = 0xFFFFFFFF },
            // a fragment stage with zero colour targets is valid only for void / discard-only shaders (cutout depth passes)
            Fragment = hasBlend || targets.Length > 0 || (keepFragmentWithNoTargets && !string.IsNullOrEmpty(fs)) ? &fragState : (FragmentState*)null
        };
        RenderPipeline* pipe = null;
        Gpu.PushErrorScope();
        pipe = Gpu.Api.DeviceCreateRenderPipeline(Gpu.Device, &desc);
        string err = Gpu.PopErrorScope();
        LastError = err;
        if (err != null && logError) Debug.LogError($"Pipeline '{label}' error: {err}");
        Marshal.FreeCoTaskMem(vsPtr); Marshal.FreeCoTaskMem(fsPtr);
        return pipe;
    }

    public static ComputePipeline* CreateComputePipeline(string label, ShaderModule* module, string entry, PipelineLayout* layout)
    {
        IntPtr entryPtr = Marshal.StringToCoTaskMemUTF8(entry);
        var desc = new ComputePipelineDescriptor
        {
            Label = Gpu.Utf8(label), Layout = layout,
            Compute = new ProgrammableStageDescriptor { Module = module, EntryPoint = (byte*)entryPtr }
        };
        Gpu.PushErrorScope();
        ComputePipeline* pipe = Gpu.Api.DeviceCreateComputePipeline(Gpu.Device, &desc);
        string err = Gpu.PopErrorScope();
        if (err != null) Debug.LogError($"Compute pipeline '{label}' error: {err}");
        Marshal.FreeCoTaskMem(entryPtr);
        return pipe;
    }
}

public enum BlendKind { None, Alpha, Additive, Premultiplied, Multiply, Subtract }

/// <summary>Fluent bind group builder.</summary>
public sealed unsafe class BindGroupBuilder
{
    readonly List<BindGroupEntry> _entries = new();
    public BindGroupBuilder Buffer(uint binding, GpuBuffer buf, ulong offset = 0, ulong size = 0)
    {
        _entries.Add(new BindGroupEntry { Binding = binding, Buffer = buf.Handle, Offset = offset, Size = size == 0 ? buf.Size : size });
        return this;
    }
    public BindGroupBuilder Texture(uint binding, TextureView* view) { _entries.Add(new BindGroupEntry { Binding = binding, TextureView = view }); return this; }
    public BindGroupBuilder Texture(uint binding, GpuTexture tex) => Texture(binding, tex.View);
    public BindGroupBuilder Sampler(uint binding, Sampler* sampler) { _entries.Add(new BindGroupEntry { Binding = binding, Sampler = sampler }); return this; }

    public BindGroup* Build(BindGroupLayout* layout, string label = null)
    {
        var arr = _entries.ToArray();
        fixed (BindGroupEntry* p = arr)
        {
            var desc = new BindGroupDescriptor { Label = label != null ? Gpu.Utf8(label) : null, Layout = layout, EntryCount = (nuint)arr.Length, Entries = p };
            BindGroup* bg = null;
            Gpu.PushErrorScope();
            bg = Gpu.Api.DeviceCreateBindGroup(Gpu.Device, &desc);
            string err = Gpu.PopErrorScope();
            if (err != null) Debug.LogError($"BindGroup '{label}' error: {err}");
            if (bg == null) throw new Exception("DeviceCreateBindGroup failed: " + label);
            return bg;
        }
    }
}

public static unsafe class Canvas
{
    public static string BytesToString(byte* p) => p == null ? null : Marshal.PtrToStringUTF8((IntPtr)p);
}
