namespace Orion.AnimationCore;

/// <summary>
/// Source channel of a raw (uncompressed) animation. The delegate is only called by the offline builder at bake frame
/// times, so it can wrap any keyframe evaluator (linear, step, cubic spline, procedural curves...). For rotations the
/// returned Vector4 holds xyzw; for translation/scale only xyz are used.
/// </summary>
public sealed class RawChannel
{
    public bool IsRotation { get; }
    readonly Func<float, Vector4> _sampler;

    public RawChannel(bool isRotation, Func<float, Vector4> sampler)
    {
        IsRotation = isRotation;
        _sampler = sampler ?? throw new ArgumentNullException(nameof(sampler));
    }

    public Vector4 Evaluate(float time) => _sampler(time);
}

/// <summary>All channels of one joint in a raw animation. Channels that are not animated stay null.</summary>
public sealed class RawJointTrack
{
    public int Joint;
    public RawChannel Translation;
    public RawChannel Rotation;
    public RawChannel Scale;
}

public sealed class RawAnimation
{
    public string Name = "";
    public float Duration;
    public readonly List<RawJointTrack> Tracks = new();
}
