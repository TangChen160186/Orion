using System.Text;

namespace Orion.Rendering;

/// <summary>
/// Custom WGSL shader pipeline: loads .wgsl files from Engine/Shaders, resolves #include directives,
/// caches compiled shader modules. Entry points are referenced by name (vs_main / fs_main / cs_main / variants).
/// </summary>
public static class ShaderLibrary
{
    static readonly Dictionary<string, string> s_Raw = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, GpuShader> s_Compiled = new(StringComparer.OrdinalIgnoreCase);
    public static string ShaderDirectory { get; private set; } = "";
    public static bool Initialized { get; private set; }

    public static void Init(string dir)
    {
        ShaderDirectory = dir;
        s_Raw.Clear(); s_Compiled.Clear();
        if (!Directory.Exists(dir)) { Debug.LogError("Shader directory not found: " + dir); return; }
        foreach (var f in Directory.GetFiles(dir, "*.wgsl", SearchOption.AllDirectories))
            s_Raw[Path.GetFileNameWithoutExtension(f)] = File.ReadAllText(f);
        Initialized = true;
    }

    public static bool Exists(string name) => s_Raw.ContainsKey(name);

    public static string GetRaw(string name) => s_Raw.TryGetValue(name, out var s) ? s : null;

    /// <summary>Returns the shader source with all #include directives expanded.</summary>
    public static string GetExpanded(string name)
    {
        var sb = new StringBuilder();
        var stack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Expand(name, sb, stack);
        return sb.ToString();
    }

    static void Expand(string name, StringBuilder sb, HashSet<string> stack)
    {
        if (!s_Raw.TryGetValue(name, out var src)) { sb.AppendLine($"// [Orion] missing shader include: {name}"); return; }
        ExpandSource(src, sb, stack);
    }

    static void ExpandSource(string src, StringBuilder sb, HashSet<string> stack)
    {
        foreach (var rawLine in src.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("#include"))
            {
                int q1 = line.IndexOf('"'), q2 = line.LastIndexOf('"');
                if (q1 >= 0 && q2 > q1)
                {
                    string inc = line.Substring(q1 + 1, q2 - q1 - 1);
                    inc = Path.GetFileNameWithoutExtension(inc);
                    if (!stack.Contains(inc)) { stack.Add(inc); Expand(inc, sb, stack); stack.Remove(inc); }
                }
                continue;
            }
            if (!line.StartsWith("//")) { sb.AppendLine(rawLine.TrimEnd()); continue; }
            sb.AppendLine(rawLine.TrimEnd());
        }
    }

    /// <summary>Expands #include directives in an arbitrary WGSL source (used for generated Shader Graph shaders).</summary>
    public static string ExpandText(string source)
    {
        var sb = new StringBuilder();
        var stack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ExpandSource(source ?? "", sb, stack);
        return sb.ToString();
    }

    public static GpuShader Get(string name)
    {
        if (s_Compiled.TryGetValue(name, out var sh)) return sh;
        string src = GetExpanded(name);
        sh = GpuFactory.CreateShader(name, src);
        s_Compiled[name] = sh;
        return sh;
    }

    public static void Reload()
    {
        s_Raw.Clear(); s_Compiled.Clear(); Initialized = false;
        if (!string.IsNullOrEmpty(ShaderDirectory)) Init(ShaderDirectory);
    }
}
