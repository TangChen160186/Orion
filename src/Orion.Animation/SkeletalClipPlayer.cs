using Orion.AnimationCore;
using CoreAnimation = Orion.AnimationCore.Animation;

namespace Orion.Animation;

/// <summary>
/// Engine-side player for a single imported skeletal clip, built on the <see cref="Orion.AnimationCore"/> runtime and a
/// shared <see cref="SkeletalRig"/>. Sampling writes only the channels a clip actually animates back to the bone
/// transforms (matching the previous SkeletalPose behaviour). Use <see cref="SamplePose"/> +
/// <see cref="WriteAnimatedChannels"/> when the pose must be modified first (root motion, IK, blending).
/// </summary>
public sealed class SkeletalClipPlayer
{
    public SkeletalRig Rig { get; private set; }
    public Transform Root => Rig.Root;
    public Skeleton Skeleton => Rig.Skeleton;
    public CoreAnimation CompiledAnimation { get; private set; }
    public LocalPose Pose { get; private set; }
    /// <summary>Number of clip skeleton tracks whose paths resolved to joints of this skeleton.</summary>
    public int ResolvedTrackCount { get; private set; }
    public bool CompiledFromDiskCache { get; private set; }
    public int JointCount => Skeleton?.JointCount ?? 0;
    /// <summary>Model-space pose filled by <see cref="UpdateModelPose"/>; feed it to IK jobs, then write back with
    /// <see cref="ModelToLocalJob"/> + <see cref="WritePoseToTransforms"/>.</summary>
    public ModelPose ModelSpacePose => _modelPose;

    readonly ModelPose _modelPose = new();

    public Transform GetJointTransform(int joint) => Rig.GetJointTransform(joint);

    public static SkeletalClipPlayer Build(Transform root, AnimationClipData clip, string clipGuid = null)
    {
        if (root == null || clip == null || !clip.HasSkeletonTracks) return null;
        var rig = SkeletalRig.Build(root);
        if (rig == null) return null;
        var compiled = rig.GetOrCompile(clip, clipGuid, out int resolved, out bool fromCache);
        if (compiled == null) return null;
        var player = new SkeletalClipPlayer
        {
            Rig = rig,
            CompiledAnimation = compiled,
            Pose = new LocalPose(rig.JointCount),
            ResolvedTrackCount = resolved,
            CompiledFromDiskCache = fromCache,
        };
        player.Pose.CopyFrom(rig.Skeleton.RestPose);
        return player;
    }

    /// <summary>Samples the compiled clip at <paramref name="time"/> into <see cref="Pose"/> (rest pose + animated channels).</summary>
    public void SamplePose(float time)
    {
        if (CompiledAnimation == null) return;
        Pose.CopyFrom(Rig.Skeleton.RestPose);
        SamplingJob.Run(CompiledAnimation, time, Pose);
    }

    /// <summary>Writes the channels animated by this clip from <see cref="Pose"/> to the bone transforms.</summary>
    public void WriteAnimatedChannels()
    {
        if (CompiledAnimation == null) return;
        Rig.WriteChannels(CompiledAnimation, Pose);
    }

    /// <summary>Samples the clip and writes the animated bone channels (single-step playback).</summary>
    public void Sample(float time)
    {
        SamplePose(time);
        WriteAnimatedChannels();
    }

    /// <summary>Computes the model-space pose of the current local <see cref="Pose"/> (needed before IK jobs).</summary>
    public void UpdateModelPose()
    {
        if (Skeleton == null) return;
        Rig.UpdateModelPose(Pose, _modelPose);
    }

    /// <summary>Writes every joint of the local <see cref="Pose"/> to its bone transform (e.g. after IK modified the pose).</summary>
    public void WritePoseToTransforms() => Rig.WriteAll(Pose);
}
