using System.Runtime.CompilerServices;
using Orion.AnimationCore;
using Orion.Assets;
using CoreAnimation = Orion.AnimationCore.Animation;

namespace Orion.Animation;

/// <summary>
/// Skeleton binding shared by single-clip and controller playback. Maps the "Skeleton" hierarchy under a model root to a
/// core <see cref="Orion.AnimationCore.Skeleton"/> (bind pose from ModelAsset.Bones when available), resolves clip bone
/// paths to joint indices once and caches compiled clips in memory (weak per-clip table) and on disk
/// (<see cref="SkeletalClipCache"/>). All sampling/IK buffers stay caller-owned, so the rig itself is allocation-free
/// per frame.
/// </summary>
public sealed class SkeletalRig
{
    public const byte FlagTranslation = 1, FlagRotation = 2, FlagScale = 4;

    public Transform Root { get; private set; }
    public Skeleton Skeleton { get; private set; }
    public Dictionary<string, int> PathToJoint { get; private set; }
    public Transform[] JointTransforms { get; private set; }
    public ulong SkeletonStamp { get; private set; }
    public int JointCount => Skeleton?.JointCount ?? 0;
    public int CacheHits, CacheMisses;

    Dictionary<Transform, int> _transformToJoint;
    readonly ConditionalWeakTable<AnimationClipData, CompiledEntry> _compiled = new();

    sealed class CompiledEntry
    {
        public CoreAnimation Animation;
        public int ResolvedTracks;
        public bool FromDiskCache;
    }

    public Transform GetJointTransform(int joint) => JointTransforms[joint];

    public static SkeletalRig Build(Transform root)
    {
        if (root == null) return null;
        var skelRoot = root.Find("Skeleton");
        if (skelRoot == null) return null;

        var transforms = new List<Transform>();
        var parents = new List<int>();
        for (int i = 0; i < skelRoot.ChildCount; i++) CollectBones(skelRoot.GetChild(i), -1, transforms, parents);
        int n = transforms.Count;
        if (n == 0) return null;

        var names = new string[n];
        var relativePaths = new string[n];
        for (int i = 0; i < n; i++)
        {
            names[i] = transforms[i].Name;
            relativePaths[i] = parents[i] < 0 ? names[i] : relativePaths[parents[i]] + "/" + names[i];
        }

        // Prefer the bind pose stored in the model asset so the rest pose is correct even while the skeleton is posed.
        var rest = new LocalPose(n);
        bool usedModel = false;
        string skeletonName = root.Name;
        var smr = root.GetComponent<SkinnedMeshRenderer>();
        var model = smr != null && !string.IsNullOrEmpty(smr.ModelGuid) ? AssetDatabase.LoadModel(smr.ModelGuid) : null;
        if (model != null && model.Bones.Count == n)
        {
            bool same = true;
            for (int i = 0; i < n; i++)
            {
                if (model.Bones[i].Parent != parents[i] || model.Bones[i].Name != names[i]) { same = false; break; }
            }
            if (same)
            {
                for (int i = 0; i < n; i++)
                {
                    rest.Translations[i] = model.Bones[i].LocalPosition;
                    rest.Rotations[i] = model.Bones[i].LocalRotation;
                    rest.Scales[i] = model.Bones[i].LocalScale;
                }
                usedModel = true;
                skeletonName = model.Name;
            }
        }
        if (!usedModel)
        {
            for (int i = 0; i < n; i++)
            {
                rest.Translations[i] = transforms[i].LocalPosition;
                rest.Rotations[i] = transforms[i].LocalRotation;
                rest.Scales[i] = transforms[i].LocalScale;
            }
        }

        var skeleton = new Skeleton(skeletonName, names, parents.ToArray(), rest);
        var pathToJoint = new Dictionary<string, int>(n);
        for (int i = 0; i < n; i++) pathToJoint[relativePaths[i]] = i;
        var transformToJoint = new Dictionary<Transform, int>(n);
        for (int i = 0; i < n; i++) transformToJoint[transforms[i]] = i;

        // Stable skeleton layout stamp for the disk cache (joint names, parents and count).
        ulong stamp = 14695981039346656037UL;
        stamp = SkeletalClipCache.Fnv1a(stamp, "v1|" + n + "|");
        for (int i = 0; i < n; i++)
        {
            stamp = SkeletalClipCache.Fnv1a(stamp, names[i]);
            stamp = SkeletalClipCache.Fnv1a(stamp, ">");
            stamp = SkeletalClipCache.Fnv1a(stamp, parents[i].ToString());
            stamp = SkeletalClipCache.Fnv1a(stamp, ";");
        }

        return new SkeletalRig
        {
            Root = root,
            Skeleton = skeleton,
            PathToJoint = pathToJoint,
            JointTransforms = transforms.ToArray(),
            SkeletonStamp = stamp,
            _transformToJoint = transformToJoint,
        };
    }

    static void CollectBones(Transform t, int parentIndex, List<Transform> list, List<int> parents)
    {
        int index = list.Count;
        list.Add(t);
        parents.Add(parentIndex);
        for (int i = 0; i < t.ChildCount; i++) CollectBones(t.GetChild(i), index, list, parents);
    }

    /// <summary>Resolves a clip bone path (relative to Skeleton, or relative to the model root) to a joint index.</summary>
    public bool ResolveTrackJoint(string path, out int joint)
    {
        joint = -1;
        if (string.IsNullOrEmpty(path)) return false;
        if (PathToJoint.TryGetValue(path, out joint)) return true;
        var t = Root.Find("Skeleton/" + path) ?? Root.Find(path);
        if (t != null && _transformToJoint.TryGetValue(t, out joint))
        {
            PathToJoint[path] = joint;
            return true;
        }
        joint = -1;
        return false;
    }

    public int CountResolvedTracks(AnimationClipData clip)
    {
        if (clip == null || !clip.HasSkeletonTracks) return 0;
        int resolved = 0;
        foreach (var track in clip.SkeletonTracks)
        {
            if (track == null || track.Times.Count == 0 || string.IsNullOrEmpty(track.Path)) continue;
            if (ResolveTrackJoint(track.Path, out _)) resolved++;
        }
        return resolved;
    }

    /// <summary>Returns the compiled compressed animation of a clip for this skeleton (cached in memory and on disk).</summary>
    public CoreAnimation GetOrCompile(AnimationClipData clip, string clipGuid, out int resolvedTracks, out bool fromDiskCache)
    {
        resolvedTracks = 0; fromDiskCache = false;
        if (clip == null || !clip.HasSkeletonTracks) return null;
        if (_compiled.TryGetValue(clip, out var entry))
        {
            resolvedTracks = entry.ResolvedTracks;
            fromDiskCache = entry.FromDiskCache;
            return entry.Animation;
        }
        resolvedTracks = CountResolvedTracks(clip);
        if (resolvedTracks == 0)
        {
            _compiled.Add(clip, new CompiledEntry());
            return null;
        }

        string cacheDir = null, cacheKey = null;
        ulong sourceStamp = 0;
        if (!string.IsNullOrEmpty(clipGuid))
        {
            var ae = AssetDatabase.GetEntry(clipGuid);
            if (ae != null)
            {
                sourceStamp = SkeletalClipCache.ComputeSourceStamp(ae.FullPath);
                cacheDir = SkeletalClipCache.CacheDir;
                cacheKey = clipGuid;
            }
        }
        var compiled = SkeletalClipCache.LoadOrCompile(clip, PathToJoint, SkeletonStamp, cacheDir, cacheKey, sourceStamp, out bool fromCache);
        if (compiled != null) { if (fromCache) CacheHits++; else CacheMisses++; }
        _compiled.Add(clip, new CompiledEntry { Animation = compiled, ResolvedTracks = resolvedTracks, FromDiskCache = fromCache });
        fromDiskCache = fromCache;
        return compiled;
    }

    public CoreAnimation GetOrCompile(AnimationClipData clip, string clipGuid = null)
        => GetOrCompile(clip, clipGuid, out _, out _);

    /// <summary>ORs the channel bits (FlagTranslation / FlagRotation / FlagScale) animated by <paramref name="animation"/> into <paramref name="flags"/>.</summary>
    public void AccumulateFlags(CoreAnimation animation, byte[] flags)
    {
        if (animation == null || flags == null) return;
        int tc = animation.TrackCount;
        for (int ti = 0; ti < tc; ti++)
        {
            int joint = animation.GetTrackJoint(ti);
            if (joint < 0 || joint >= flags.Length) continue;
            var fl = animation.GetTrackFlags(ti);
            byte bits = 0;
            if ((fl & AnimationTrackFlags.Translation) != 0) bits |= FlagTranslation;
            if ((fl & AnimationTrackFlags.Rotation) != 0) bits |= FlagRotation;
            if ((fl & AnimationTrackFlags.Scale) != 0) bits |= FlagScale;
            flags[joint] |= bits;
        }
    }

    /// <summary>Writes the channels actually animated by <paramref name="animation"/> from the pose to the bone transforms.</summary>
    public void WriteChannels(CoreAnimation animation, LocalPose pose)
    {
        if (animation == null || pose == null) return;
        int tc = animation.TrackCount;
        for (int ti = 0; ti < tc; ti++)
        {
            int joint = animation.GetTrackJoint(ti);
            var t = JointTransforms[joint];
            if (t == null || t.IsDestroyed) continue;
            var flags = animation.GetTrackFlags(ti);
            if ((flags & AnimationTrackFlags.Translation) != 0) t.LocalPosition = pose.Translations[joint];
            if ((flags & AnimationTrackFlags.Rotation) != 0) t.LocalRotation = pose.Rotations[joint];
            if ((flags & AnimationTrackFlags.Scale) != 0) t.LocalScale = pose.Scales[joint];
        }
    }

    /// <summary>Writes every joint whose channel bits are set in <paramref name="flags"/> from the pose to the bone transforms.</summary>
    public void WriteMasked(LocalPose pose, byte[] flags)
    {
        if (pose == null || flags == null) return;
        int n = Math.Min(JointTransforms.Length, Math.Min(pose.JointCount, flags.Length));
        for (int j = 0; j < n; j++)
        {
            byte b = flags[j];
            if (b == 0) continue;
            var t = JointTransforms[j];
            if (t == null || t.IsDestroyed) continue;
            if ((b & FlagTranslation) != 0) t.LocalPosition = pose.Translations[j];
            if ((b & FlagRotation) != 0) t.LocalRotation = pose.Rotations[j];
            if ((b & FlagScale) != 0) t.LocalScale = pose.Scales[j];
        }
    }

    /// <summary>Writes the full local pose (all joints, all channels) to the bone transforms (e.g. after IK).</summary>
    public void WriteAll(LocalPose pose)
    {
        if (pose == null) return;
        int n = Math.Min(JointTransforms.Length, pose.JointCount);
        for (int j = 0; j < n; j++)
        {
            var t = JointTransforms[j];
            if (t == null || t.IsDestroyed) continue;
            t.LocalPosition = pose.Translations[j];
            t.LocalRotation = pose.Rotations[j];
            t.LocalScale = pose.Scales[j];
        }
    }

    public void UpdateModelPose(LocalPose localPose, ModelPose modelPose)
    {
        if (Skeleton == null || localPose == null || modelPose == null) return;
        LocalToModelJob.Run(Skeleton, localPose, modelPose, false);
    }
}
