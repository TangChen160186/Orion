using System.Runtime.InteropServices;
using Silk.NET.Core.Contexts;
using Silk.NET.WebGPU;

namespace Orion.Rendering;

/// <summary>Low level WebGPU (wgpu-native via Silk.NET) context: instance, adapter, device, queue.</summary>
public static unsafe class Gpu
{
    public static WebGPU Api { get; private set; }
    public static Instance* Instance { get; private set; }
    public static Adapter* Adapter { get; private set; }
    public static Device* Device { get; private set; }
    public static Queue* Queue { get; private set; }
    public static Surface* WindowSurface { get; private set; }
    public static TextureFormat SurfaceFormat { get; private set; }
    public static string AdapterName { get; private set; } = "";
    public static string BackendName { get; private set; } = "";
    public static bool Initialized { get; private set; }
    /// <summary>True when the WebGPU device was created with the texture-compression-bc feature (BC1/BC3/BC4/BC5/BC7 usable).</summary>
    public static bool SupportsBcTextures { get; private set; }
    public static bool EnableValidationLogs = true;

    public static event Action<string> ErrorReported;
    public static int ValidationErrorCount;
    public static int LiveTextures;
    public static long LiveTextureBytes;

    static readonly Dictionary<string, IntPtr> s_Utf8Cache = new();

    [DllImport("wgpu_native", CallingConvention = CallingConvention.Cdecl)]
    static extern uint wgpuDevicePoll(Device* device, uint wait, void* wrappedSubmissionIndex);

    /// <summary>Drives wgpu-native's device poll loop (needed for buffer map callbacks).</summary>
    public static void Poll() { if (Device != null) wgpuDevicePoll(Device, 1, null); }

    public static string PtrToString(byte* p) => p == null ? null : Marshal.PtrToStringUTF8((IntPtr)p);

    public static void Init(INativeWindowSource window = null)
    {
        if (Initialized) return;
        Api = WebGPU.GetApi();
        var instDesc = new InstanceDescriptor();
        Instance = Api.CreateInstance(&instDesc);

        Surface* surface = null;
        if (window != null)
        {
            surface = WebGPUSurface.CreateWebGPUSurface(window, Api, Instance);
            WindowSurface = surface;
        }

        var opts = new RequestAdapterOptions { PowerPreference = PowerPreference.HighPerformance, CompatibleSurface = surface };
        Adapter* adapter = null; int status = -1; string msg = "";
        var cb = new PfnRequestAdapterCallback((s, a, m, ud) => { status = (int)s; adapter = a; msg = PtrToString(m); });
        Api.InstanceRequestAdapter(Instance, &opts, cb, null);
        for (int i = 0; i < 1000 && status < 0; i++) Thread.Sleep(5);
        if (adapter == null) throw new Exception("Failed to find a compatible GPU adapter: " + msg);
        Adapter = adapter;

        var props = new AdapterProperties();
        Api.AdapterGetProperties(Adapter, &props);
        AdapterName = PtrToString(props.Name) ?? "Unknown GPU";
        BackendName = props.BackendType.ToString();

        Device* device = null; int dstatus = -1; string dmsg = "";
        var dcb = new PfnRequestDeviceCallback((s, d, m, ud) => { dstatus = (int)s; device = d; dmsg = PtrToString(m); });
        // enable BC (DXT/BCn) block compression when the adapter supports it — used by the asset pipeline for imported textures
        bool bcSupported = false;
        try { bcSupported = Api.AdapterHasFeature(Adapter, FeatureName.TextureCompressionBC); } catch { bcSupported = false; }
        SupportsBcTextures = bcSupported;
        var devDesc = new DeviceDescriptor();
        FeatureName bcFeature = FeatureName.TextureCompressionBC;
        if (bcSupported)
        {
            devDesc.RequiredFeatureCount = 1;
            devDesc.RequiredFeatures = &bcFeature;
        }
        Api.AdapterRequestDevice(Adapter, &devDesc, dcb, null);
        for (int i = 0; i < 1000 && dstatus < 0; i++) Thread.Sleep(5);
        if (device == null) throw new Exception("Failed to create WebGPU device: " + dmsg);
        Device = device;
        Queue = Api.DeviceGetQueue(Device);

        Api.DeviceSetUncapturedErrorCallback(Device, new PfnErrorCallback((type, m, ud) =>
        {
            string s = $"[WebGPU {type}] {PtrToString(m)}";
            ValidationErrorCount++;
            Debug.LogError(s);
            ErrorReported?.Invoke(s);
        }), null);

        if (surface != null)
        {
            SurfaceFormat = Api.SurfaceGetPreferredFormat(surface, Adapter);
        }
        Initialized = true;
        Debug.Log($"WebGPU initialized: {AdapterName} | {BackendName} | surface format {SurfaceFormat}");
    }

    public static TextureFormat GetPreferredSurfaceFormat() => SurfaceFormat;

    /// <summary>Returns a cached UTF-8 native string for labels (no per-frame native allocations).</summary>
    public static byte* Utf8(string s)
    {
        if (s == null) return null;
        lock (s_Utf8Cache)
        {
            if (!s_Utf8Cache.TryGetValue(s, out var p)) { p = Marshal.StringToCoTaskMemUTF8(s); s_Utf8Cache[s] = p; }
            return (byte*)p;
        }
    }

    public static void ConfigureSurface(uint width, uint height)
    {
        if (WindowSurface == null) return;
        var sc = new SurfaceConfiguration
        {
            Device = Device, Format = SurfaceFormat, Usage = TextureUsage.RenderAttachment,
            Width = Math.Max(1, width), Height = Math.Max(1, height), PresentMode = PresentMode.Fifo
        };
        Api.SurfaceConfigure(WindowSurface, &sc);
    }

    public static bool AcquireSurfaceTexture(out Texture* texture, out TextureView* view, out SurfaceGetCurrentTextureStatus status)
    {
        var st = new SurfaceTexture();
        Api.SurfaceGetCurrentTexture(WindowSurface, &st);
        status = st.Status;
        texture = st.Texture; view = null;
        if (texture == null) return false;
        var vd = new TextureViewDescriptor
        {
            Format = SurfaceFormat, Dimension = TextureViewDimension.Dimension2D, MipLevelCount = 1, ArrayLayerCount = 1, Aspect = TextureAspect.All
        };
        view = Api.TextureCreateView(texture, &vd);
        return view != null;
    }

    public static void Present() { if (WindowSurface != null) Api.SurfacePresent(WindowSurface); }

    /// <summary>Runs a validation error scope and returns the first error message (or null).</summary>
    public static string CaptureValidation(Action action)
    {
        PushErrorScope();
        action();
        return PopErrorScope();
    }

    public static void PushErrorScope() => Api.DevicePushErrorScope(Device, ErrorFilter.Validation);

    public static string PopErrorScope()
    {
        string captured = null;
        var cb = new PfnErrorCallback((type, msg, ud) => { if (type != ErrorType.NoError) captured = PtrToString(msg); });
        Api.DevicePopErrorScope(Device, cb, null);
        return captured;
    }
}
