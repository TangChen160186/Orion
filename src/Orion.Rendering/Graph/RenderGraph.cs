using Silk.NET.WebGPU;
using WgpuColor = Silk.NET.WebGPU.Color;

namespace Orion.Rendering;

public readonly struct TextureHandle
{
    public readonly int Id;
    public TextureHandle(int id) { Id = id; }
    public bool IsValid => Id >= 0;
}

public sealed class TextureDesc
{
    public string Name = "Texture";
    public TextureFormat Format = TextureFormat.Rgba16float;
    public TextureUsage Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding;
    public bool Relative = true;       // size relative to the render target
    public float ScaleX = 1f, ScaleY = 1f;
    public int Width = 0, Height = 0;   // used when Relative == false
    public int Mips = 1;
    public bool Persistent = false;     // graph output, allocated fresh per execution, not pooled
    public TextureViewDimension ViewDimension = TextureViewDimension.Dimension2D;
    public TextureDimension Dimension = TextureDimension.Dimension2D;

    public bool IsDepth => Format is TextureFormat.Depth16Unorm or TextureFormat.Depth24Plus or TextureFormat.Depth24PlusStencil8 or TextureFormat.Depth32float or TextureFormat.Depth32floatStencil8;

    public TextureDesc Clone() => (TextureDesc)MemberwiseClone();
    public TextureDesc WithFormat(TextureFormat f) { Format = f; return this; }
    public TextureDesc Named(string n) { Name = n; return this; }
    public TextureDesc Half() { ScaleX = 0.5f; ScaleY = 0.5f; return this; }
    public TextureDesc Scaled(float s) { ScaleX = s; ScaleY = s; return this; }
    public TextureDesc Output() { Persistent = true; return this; }
}

public sealed unsafe class RenderPassContext
{
    public RenderPassEncoder* Encoder;
    public RenderGraph Graph;
    internal Dictionary<int, GpuTexture> Active;
    public TextureView* View(TextureHandle h) => Active[h.Id].View;
    public GpuTexture Texture(TextureHandle h) => Active[h.Id];
    public int Width(TextureHandle h) => Active[h.Id].Width;
    public int Height(TextureHandle h) => Active[h.Id].Height;
    public int TargetWidth => Graph.TargetWidth;
    public int TargetHeight => Graph.TargetHeight;
}

public sealed unsafe class ComputePassContext
{
    public ComputePassEncoder* Encoder;
    public RenderGraph Graph;
    internal Dictionary<int, GpuTexture> Active;
    public TextureView* View(TextureHandle h) => Active[h.Id].View;
    public GpuTexture Texture(TextureHandle h) => Active[h.Id];
    public int Width(TextureHandle h) => Active[h.Id].Width;
    public int Height(TextureHandle h) => Active[h.Id].Height;
    public int TargetWidth => Graph.TargetWidth;
    public int TargetHeight => Graph.TargetHeight;
}

/// <summary>
/// Unity-style RenderGraph: passes declare texture resources and reads/writes; the graph culls unused passes,
/// computes resource lifetimes, aliases transient textures through a pool and executes passes in order.
/// </summary>
public sealed unsafe class RenderGraph
{
    internal sealed class ResourceData
    {
        public TextureDesc Desc;
        public GpuTexture Imported;
        public int FirstUse = int.MaxValue, LastUse = -1;
        public List<int> Writers = new();
        public List<int> Readers = new();
        public bool IsOutput => Desc.Persistent && Imported == null;
    }

    internal sealed class PassData
    {
        public string Name;
        public bool IsCompute;
        public bool AlwaysExecute;
        public bool Enabled = true;
        public bool Culled;
        public readonly List<Attachment> Attachments = new();
        public readonly List<int> Reads = new();
        public readonly List<int> Writes = new();
        public Action<RenderPassContext> RasterFunc;
        public Action<ComputePassContext> ComputeFunc;
    }

    internal struct Attachment
    {
        public int Resource;
        public bool IsDepth;
        public int Slot;
        public LoadOp LoadOp;
        public StoreOp StoreOp;
        public Color ClearColor;
        public float ClearDepth;
        public bool ReadOnly;
    }

    struct CachedTexture { public GpuTexture Texture; public RenderGraph GraphOwner; }
    static readonly Dictionary<string, Stack<GpuTexture>> s_Pool = new();

    internal readonly List<ResourceData> _resources = new();
    internal readonly List<PassData> _passes = new();
    readonly Dictionary<int, GpuTexture> _outputs = new();
    public string Name { get; }
    public int TargetWidth { get; private set; }
    public int TargetHeight { get; private set; }

    public RenderGraph(string name = "Frame") { Name = name; }

    public TextureHandle ImportTexture(string name, GpuTexture tex)
    {
        _resources.Add(new ResourceData { Desc = new TextureDesc { Name = name, Format = tex.Format, Width = tex.Width, Height = tex.Height, Persistent = true }, Imported = tex });
        return new TextureHandle(_resources.Count - 1);
    }

    /// <summary>Declares a texture resource without attaching it to a pass (attach/use it later from any pass).</summary>
    public TextureHandle DeclareTexture(TextureDesc desc)
    {
        _resources.Add(new ResourceData { Desc = desc.Clone() });
        return new TextureHandle(_resources.Count - 1);
    }

    public RenderGraphBuilder AddRasterPass(string name)
    {
        var p = new PassData { Name = name, IsCompute = false };
        _passes.Add(p);
        return new RenderGraphBuilder(this, p);
    }

    public RenderGraphBuilder AddComputePass(string name)
    {
        var p = new PassData { Name = name, IsCompute = true };
        _passes.Add(p);
        return new RenderGraphBuilder(this, p);
    }

    public GpuTexture GetTexture(TextureHandle h) => h.IsValid && _outputs.TryGetValue(h.Id, out var t) ? t : null;

    public IEnumerable<string> GetPassNames() => _passes.Where(p => !p.Culled && p.Enabled).Select(p => p.Name);

    // ------------------------------------------------------------------ compile
    void Compile()
    {
        for (int i = 0; i < _passes.Count; i++)
        {
            var p = _passes[i];
            p.Culled = !p.Enabled;
        }
        // Determine alive passes: always-execute passes and writers of persistent outputs
        var alive = new bool[_passes.Count];
        var queue = new Queue<int>();
        for (int i = 0; i < _passes.Count; i++)
        {
            var p = _passes[i];
            if (p.Culled) continue;
            bool isAlive = p.AlwaysExecute;
            if (!isAlive)
                foreach (int w in p.Writes) if (_resources[w].IsOutput) { isAlive = true; break; }
            if (isAlive && !alive[i]) { alive[i] = true; queue.Enqueue(i); }
        }
        // Back-propagate: if a pass is alive, every pass that writes a resource it reads (and comes earlier) is alive.
        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            var p = _passes[idx];
            foreach (int r in p.Reads)
            {
                var res = _resources[r];
                foreach (int w in res.Writers)
                {
                    if (w >= idx) continue;
                    if (!_passes[w].Culled && !alive[w]) { alive[w] = true; queue.Enqueue(w); }
                }
            }
        }
        for (int i = 0; i < _passes.Count; i++) if (!alive[i]) _passes[i].Culled = true;

        // Lifetimes
        foreach (var r in _resources) { r.FirstUse = int.MaxValue; r.LastUse = -1; }
        for (int i = 0; i < _passes.Count; i++)
        {
            var p = _passes[i];
            if (p.Culled) continue;
            foreach (int w in p.Writes) Touch(_resources[w], i);
            foreach (int r in p.Reads) Touch(_resources[r], i);
        }
    }

    static void Touch(ResourceData r, int passIndex)
    {
        if (passIndex < r.FirstUse) r.FirstUse = passIndex;
        if (passIndex > r.LastUse) r.LastUse = passIndex;
    }

    void ResolveSize(ResourceData r)
    {
        if (r.Imported != null) return;
        var d = r.Desc;
        if (d.Relative)
        {
            d.Width = Math.Max(1, (int)MathF.Round(TargetWidth * d.ScaleX));
            d.Height = Math.Max(1, (int)MathF.Round(TargetHeight * d.ScaleY));
        }
        else { d.Width = Math.Max(1, d.Width); d.Height = Math.Max(1, d.Height); }
    }

    static string PoolKey(TextureDesc d) => $"{(int)d.Format}_{d.Width}x{d.Height}_{d.Mips}_{d.ViewDimension}_{d.Usage}_{d.Dimension}";

    GpuTexture Acquire(ResourceData r)
    {
        var d = r.Desc;
        if (d.Persistent)
        {
            return new GpuTexture(d.Width, d.Height, d.Format, d.Usage, d.Name, d.Mips, 1, d.ViewDimension, d.Dimension);
        }
        string key = PoolKey(d);
        if (s_Pool.TryGetValue(key, out var stack) && stack.Count > 0) return stack.Pop();
        return new GpuTexture(d.Width, d.Height, d.Format, d.Usage, d.Name, d.Mips, 1, d.ViewDimension, d.Dimension);
    }

    void Release(ResourceData r, GpuTexture tex)
    {
        if (r.Desc.Persistent) { _outputs[r.Desc.Persistent ? _resources.IndexOf(r) : -1] = tex; return; }
        string key = PoolKey(r.Desc);
        if (!s_Pool.TryGetValue(key, out var stack)) s_Pool[key] = stack = new Stack<GpuTexture>();
        stack.Push(tex);
    }

    /// <summary>Executes the graph: culls, aliases resources and records all passes into the encoder.</summary>
    public void Execute(CommandEncoder* encoder, int targetWidth, int targetHeight)
    {
        TargetWidth = Math.Max(1, targetWidth); TargetHeight = Math.Max(1, targetHeight);
        _outputs.Clear();
        Compile();
        foreach (var r in _resources) ResolveSize(r);

        var active = new Dictionary<int, GpuTexture>();
        var pooledThisFrame = new HashSet<int>();

        for (int i = 0; i < _passes.Count; i++)
        {
            var p = _passes[i];
            if (p.Culled) continue;

            // acquire resources whose lifetime starts here
            foreach (int w in p.Writes) AcquireIfNeeded(w);
            foreach (int rIdx in p.Reads) AcquireIfNeeded(rIdx);
            void AcquireIfNeeded(int idx)
            {
                var res = _resources[idx];
                if (active.ContainsKey(idx) || res.Imported != null) return;
                if (res.FirstUse <= i && res.LastUse >= i)
                {
                    active[idx] = Acquire(res);
                }
            }
            foreach (int rIdx in p.Reads) if (_resources[rIdx].Imported != null) active[rIdx] = _resources[rIdx].Imported;

            if (p.IsCompute)
            {
                var desc = new ComputePassDescriptor();
                var pass = Gpu.Api.CommandEncoderBeginComputePass(encoder, &desc);
                var ctx = new ComputePassContext { Encoder = pass, Graph = this, Active = active };
                p.ComputeFunc?.Invoke(ctx);
                Gpu.Api.ComputePassEncoderEnd(pass);
                Gpu.Api.ComputePassEncoderRelease(pass);
            }
            else
            {
                RecordRaster(encoder, p, active);
            }

            // release resources whose lifetime ends here
            foreach (var kv in active.ToArray())
            {
                int idx = kv.Key;
                var res = _resources[idx];
                if (res.Imported == null && res.LastUse == i)
                {
                    Release(res, kv.Value);
                    if (res.Desc.Persistent) _outputs[idx] = kv.Value;
                    active.Remove(idx);
                }
            }
        }
        // release anything still held (e.g. imported)
        active.Clear();
    }

    void RecordRaster(CommandEncoder* encoder, PassData p, Dictionary<int, GpuTexture> active)
    {
        var colorAtts = new List<RenderPassColorAttachment>();
        RenderPassDepthStencilAttachment depthAtt = default;
        bool hasDepth = false;

        // color attachments sorted by slot
        foreach (var a in p.Attachments.Where(a => !a.IsDepth).OrderBy(a => a.Slot))
        {
            var tex = active[a.Resource];
            colorAtts.Add(new RenderPassColorAttachment
            {
                View = tex.View, DepthSlice = uint.MaxValue, ResolveTarget = null,
                LoadOp = a.LoadOp, StoreOp = a.StoreOp, ClearValue = new WgpuColor { R = a.ClearColor.r, G = a.ClearColor.g, B = a.ClearColor.b, A = a.ClearColor.a }
            });
        }
        foreach (var a in p.Attachments.Where(a => a.IsDepth))
        {
            var tex = active[a.Resource];
            depthAtt = new RenderPassDepthStencilAttachment
            {
                View = tex.View, DepthLoadOp = a.LoadOp, DepthStoreOp = StoreOp.Store, DepthClearValue = a.ClearDepth,
                DepthReadOnly = false, StencilLoadOp = LoadOp.Load, StencilStoreOp = StoreOp.Discard, StencilClearValue = 0, StencilReadOnly = true
            };
            hasDepth = true;
        }

        var colorArr = colorAtts.ToArray();
        RenderPassDescriptor desc = new()
        {
            Label = Gpu.Utf8(p.Name),
            ColorAttachmentCount = (nuint)colorArr.Length,
            DepthStencilAttachment = hasDepth ? &depthAtt : null,
        };
        fixed (RenderPassColorAttachment* cp = colorArr)
        {
            desc.ColorAttachments = colorArr.Length > 0 ? cp : null;
            Gpu.PushErrorScope();
            var pass = Gpu.Api.CommandEncoderBeginRenderPass(encoder, &desc);
            var ctx = new RenderPassContext { Encoder = pass, Graph = this, Active = active };
            p.RasterFunc?.Invoke(ctx);
            Gpu.Api.RenderPassEncoderEnd(pass);
            Gpu.Api.RenderPassEncoderRelease(pass);
            string err = Gpu.PopErrorScope();
            if (err != null) Debug.LogError($"RenderPass '{p.Name}' error: {err}");
        }
    }

    public static void TrimPool()
    {
        foreach (var stack in s_Pool.Values) while (stack.Count > 0) stack.Pop().Dispose();
        s_Pool.Clear();
    }
}

public sealed class RenderGraphBuilder
{
    readonly RenderGraph _graph;
    readonly RenderGraph.PassData _pass;

    internal RenderGraphBuilder(RenderGraph graph, RenderGraph.PassData pass) { _graph = graph; _pass = pass; }

    public bool AlwaysExecute { get => _pass.AlwaysExecute; set => _pass.AlwaysExecute = value; }
    public string Name => _pass.Name;

    public TextureHandle CreateTexture(TextureDesc desc)
    {
        _graph._resources.Add(new RenderGraph.ResourceData { Desc = desc.Clone() });
        int id = _graph._resources.Count - 1;
        _pass.Writes.Add(id);
        _graph._resources[id].Writers.Add(_graph._passes.IndexOf(_pass));
        return new TextureHandle(id);
    }

    public void UseTexture(TextureHandle h)
    {
        if (!h.IsValid) return;
        if (!_pass.Reads.Contains(h.Id)) { _pass.Reads.Add(h.Id); _graph._resources[h.Id].Readers.Add(_graph._passes.IndexOf(_pass)); }
    }

    public void UseTexture(TextureHandle h, int passHint) => UseTextureAlt(h);

    void UseTextureAlt(TextureHandle h)
    {
        if (!h.IsValid) return;
        if (!_pass.Reads.Contains(h.Id)) { _pass.Reads.Add(h.Id); }
    }

    public void SetRenderAttachment(TextureHandle h, int slot = 0, LoadOp load = LoadOp.Clear, StoreOp store = StoreOp.Store, Color clear = default)
    {
        int idx = _graph._passes.IndexOf(_pass);
        if (!_graph._resources[h.Id].Writers.Contains(idx)) _graph._resources[h.Id].Writers.Add(idx);
        _pass.Writes.Add(h.Id);
        _pass.Attachments.Add(new RenderGraph.Attachment { Resource = h.Id, IsDepth = false, Slot = slot, LoadOp = load, StoreOp = store, ClearColor = clear });
    }

    public void SetDepthAttachment(TextureHandle h, LoadOp load = LoadOp.Clear, StoreOp store = StoreOp.Discard, float clearDepth = 1f, bool readOnly = false)
    {
        int idx = _graph._passes.IndexOf(_pass);
        if (readOnly)
        {
            if (!_pass.Reads.Contains(h.Id)) { _pass.Reads.Add(h.Id); _graph._resources[h.Id].Readers.Add(idx); }
        }
        else
        {
            if (!_graph._resources[h.Id].Writers.Contains(idx)) _graph._resources[h.Id].Writers.Add(idx);
            _pass.Writes.Add(h.Id);
        }
        _pass.Attachments.Add(new RenderGraph.Attachment { Resource = h.Id, IsDepth = true, LoadOp = load, StoreOp = store, ClearDepth = clearDepth, ReadOnly = readOnly });
    }

    public void SetRenderFunc(Action<RenderPassContext> record) => _pass.RasterFunc = record;
    public void SetComputeFunc(Action<ComputePassContext> record) => _pass.ComputeFunc = record;
}
