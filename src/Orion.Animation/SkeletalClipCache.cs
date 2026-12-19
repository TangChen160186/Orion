using Orion.AnimationCore;
using CoreAnimation = Orion.AnimationCore.Animation;

namespace Orion.Animation;

/// <summary>
/// On-disk cache for compiled skeletal clips: `&lt;cacheDir&gt;/&lt;clipGuid&gt;_&lt;skeletonStamp&gt;.animc`.
/// The header stores the source stamp (source file mtime+size) and the skeleton stamp (joint layout); when either
/// changes the clip is recompiled from the engine tracks and the artifact is rewritten. Loads validate the magic,
/// version and stamps, so corrupted or stale artifacts safely fall back to a fresh compile.
/// </summary>
public static class SkeletalClipCache
{
    public static string CacheDir => Path.Combine(Assets.AssetDatabase.ArtifactDir, "AnimCache");

    public static string CacheFilePath(string cacheDir, string cacheKey, ulong skeletonStamp)
        => Path.Combine(cacheDir, cacheKey + "_" + skeletonStamp.ToString("x16") + ".animc");

    public static CoreAnimation LoadOrCompile(AnimationClipData clip, IReadOnlyDictionary<string, int> pathToJoint,
        ulong skeletonStamp, string cacheDir, string cacheKey, ulong sourceStamp, out bool fromCache)
    {
        fromCache = false;
        if (clip == null) return null;
        string file = null;
        if (!string.IsNullOrEmpty(cacheDir) && !string.IsNullOrEmpty(cacheKey) && sourceStamp != 0)
        {
            file = CacheFilePath(cacheDir, cacheKey, skeletonStamp);
            if (File.Exists(file))
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(file);
                    if (AnimationBinary.TryFromBytes(bytes, out var cached, out ulong src, out ulong skel) && cached != null
                        && src == sourceStamp && skel == skeletonStamp)
                    {
                        fromCache = true;
                        return cached;
                    }
                }
                catch { /* corrupt or unreadable cache -> recompile */ }
            }
        }

        var compiled = SkeletalClipCompiler.Compile(clip, pathToJoint);
        if (compiled == null) return null;
        if (file != null)
        {
            try
            {
                Directory.CreateDirectory(cacheDir);
                byte[] bytes = AnimationBinary.ToBytes(compiled, sourceStamp, skeletonStamp);
                File.WriteAllBytes(file, bytes);
            }
            catch { /* caching is best-effort */ }
        }
        return compiled;
    }

    /// <summary>Stable FNV-1a 64-bit hash of the clip source file stamp (mtime ticks + byte length).</summary>
    public static ulong ComputeSourceStamp(string fullPath)
    {
        try
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return 0;
            var fi = new FileInfo(fullPath);
            return Mix((ulong)fi.LastWriteTimeUtc.Ticks, (ulong)fi.Length);
        }
        catch { return 0; }
    }

    public static ulong Mix(ulong a, ulong b)
    {
        const ulong P = 1099511628211UL;
        ulong h = 14695981039346656037UL;
        for (int i = 0; i < 8; i++) { h ^= (a >> (i * 8)) & 0xFF; h *= P; }
        for (int i = 0; i < 8; i++) { h ^= (b >> (i * 8)) & 0xFF; h *= P; }
        return h;
    }

    public static ulong Fnv1a(ulong seed, string text)
    {
        const ulong P = 1099511628211UL;
        ulong h = seed;
        if (text != null) foreach (char ch in text) { h ^= (byte)(ch & 0xFF); h *= P; h ^= (byte)(ch >> 8); h *= P; }
        return h;
    }
}
