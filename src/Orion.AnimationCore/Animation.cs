using System.Runtime.CompilerServices;

namespace Orion.AnimationCore;

[Flags]
public enum AnimationTrackFlags : byte
{
    None = 0,
    Translation = 1 << 0,
    Rotation = 1 << 1,
    Scale = 1 << 2,
    /// <summary>The channel had a single quantized key (all frames identical) and is stored as one key.</summary>
    TranslationConstant = 1 << 3,
    RotationConstant = 1 << 4,
    ScaleConstant = 1 << 5,
}

/// <summary>
/// Compressed, immutable skeletal animation clip (the runtime counterpart of an offline baked clip).
/// All tracks are baked at one fixed frame rate, so sampling needs no binary search: the frame index is derived directly
/// from the normalized time. Data is stored structure-of-arrays in flat packed buffers:
///   rotations  : 32-bit smallest-three quaternions (4 bytes / key)
///   translation: 3 x uint16 range-quantized against a per-track min/extent (6 bytes / key)
///   scale      : same as translation
/// Constant and leading/trailing-static keys are trimmed to a single frame range per channel, so static channels cost one key
/// instead of one key per frame.
/// </summary>
public sealed class Animation
{
    public string Name { get; }
    public float Duration { get; }
    public int FrameCount { get; }
    public float SampleRate => Duration > 1e-8f ? (FrameCount - 1) / Duration : 0f;
    public int TrackCount { get; }
    /// <summary>Highest joint index referenced by any track (used for output pose size validation).</summary>
    public int MaxJoint { get; }
    /// <summary>Size of the equivalent uncompressed fixed-rate float data (rotation 16B, vector 12B per frame).</summary>
    public long RawSizeBytes { get; }
    /// <summary>Actual packed size of all key and metadata arrays owned by this animation.</summary>
    public long DataSizeBytes { get; }
    public float CompressionRatio => RawSizeBytes > 0 ? (float)DataSizeBytes / RawSizeBytes : 0f;

    public int RotationKeyCount => RotData.Length;
    public int TranslationKeyCount => TransData.Length / 3;
    public int ScaleKeyCount => ScaleData.Length / 3;

    internal readonly int[] TrackJoint;
    internal readonly AnimationTrackFlags[] TrackFlags;
    internal readonly int[] TransOffset, TransFirst, TransLast;
    internal readonly Vector3[] TransMin, TransScale;
    internal readonly ushort[] TransData;
    internal readonly int[] RotOffset, RotFirst, RotLast;
    internal readonly uint[] RotData;
    internal readonly int[] ScaleOffset, ScaleFirst, ScaleLast;
    internal readonly Vector3[] ScaleMin, ScaleScale;
    internal readonly ushort[] ScaleData;

    public int GetTrackJoint(int trackIndex) => TrackJoint[trackIndex];
    public AnimationTrackFlags GetTrackFlags(int trackIndex) => TrackFlags[trackIndex];

    internal Animation(string name, float duration, int frameCount, int maxJoint, long rawSizeBytes,
        int[] trackJoint, AnimationTrackFlags[] flags,
        int[] transOffset, int[] transFirst, int[] transLast, Vector3[] transMin, Vector3[] transScale, ushort[] transData,
        int[] rotOffset, int[] rotFirst, int[] rotLast, uint[] rotData,
        int[] scaleOffset, int[] scaleFirst, int[] scaleLast, Vector3[] scaleMin, Vector3[] scaleScale, ushort[] scaleData)
    {
        Name = name;
        Duration = duration;
        FrameCount = frameCount;
        MaxJoint = maxJoint;
        RawSizeBytes = rawSizeBytes;
        TrackCount = trackJoint.Length;
        TrackJoint = trackJoint; TrackFlags = flags;
        TransOffset = transOffset; TransFirst = transFirst; TransLast = transLast; TransMin = transMin; TransScale = transScale; TransData = transData;
        RotOffset = rotOffset; RotFirst = rotFirst; RotLast = rotLast; RotData = rotData;
        ScaleOffset = scaleOffset; ScaleFirst = scaleFirst; ScaleLast = scaleLast; ScaleMin = scaleMin; ScaleScale = scaleScale; ScaleData = scaleData;
        long bytes = 0;
        bytes += Bytes(trackJoint) + Bytes(flags) + Bytes(transOffset) + Bytes(transFirst) + Bytes(transLast) + Bytes(transMin) + Bytes(transScale) + Bytes(transData);
        bytes += Bytes(rotOffset) + Bytes(rotFirst) + Bytes(rotLast) + Bytes(rotData);
        bytes += Bytes(scaleOffset) + Bytes(scaleFirst) + Bytes(scaleLast) + Bytes(scaleMin) + Bytes(scaleScale) + Bytes(scaleData);
        DataSizeBytes = bytes;
    }

    static long Bytes<T>(T[] array) => array == null ? 0L : (long)array.Length * Unsafe.SizeOf<T>();
}
