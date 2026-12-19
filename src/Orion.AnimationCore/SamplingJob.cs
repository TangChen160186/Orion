namespace Orion.AnimationCore;

/// <summary>
/// Samples a compressed <see cref="Animation"/> at a local time into a caller-owned <see cref="LocalPose"/>.
/// Zero allocations; only joints with tracks are written, untouched joints keep whatever the pose held before (typically
/// the rest pose copied by the caller). Frame lookup is O(1) because all channels share one fixed frame grid.
/// </summary>
public static class SamplingJob
{
    public static void Run(Animation animation, float time, LocalPose output)
    {
        if (animation == null) throw new ArgumentNullException(nameof(animation));
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (output.JointCount <= animation.MaxJoint)
            throw new ArgumentException($"Output pose has {output.JointCount} joints but the animation references joint {animation.MaxJoint}.", nameof(output));

        int frameCount = animation.FrameCount;
        float f;
        if (frameCount <= 1 || time <= 0f) f = 0f;
        else if (time >= animation.Duration) f = frameCount - 1;
        else f = time * (frameCount - 1) / animation.Duration;

        int trackCount = animation.TrackCount;
        var trackJoint = animation.TrackJoint;
        var flags = animation.TrackFlags;
        var outT = output.Translations; var outR = output.Rotations; var outS = output.Scales;

        var rotData = animation.RotData; var rotFirst = animation.RotFirst; var rotLast = animation.RotLast; var rotOffset = animation.RotOffset;
        var transData = animation.TransData; var transFirst = animation.TransFirst; var transLast = animation.TransLast; var transOffset = animation.TransOffset;
        var transMin = animation.TransMin; var transScale = animation.TransScale;
        var scaleData = animation.ScaleData; var scaleFirst = animation.ScaleFirst; var scaleLast = animation.ScaleLast; var scaleOffset = animation.ScaleOffset;
        var scaleMin = animation.ScaleMin; var scaleScale = animation.ScaleScale;

        for (int ti = 0; ti < trackCount; ti++)
        {
            int joint = trackJoint[ti];
            var fl = flags[ti];
            if ((fl & AnimationTrackFlags.Translation) != 0)
                outT[joint] = SampleVec3(transData, transMin[ti], transScale[ti], f, transFirst[ti], transLast[ti], transOffset[ti]);
            if ((fl & AnimationTrackFlags.Rotation) != 0)
                outR[joint] = SampleRotation(rotData, f, rotFirst[ti], rotLast[ti], rotOffset[ti]);
            if ((fl & AnimationTrackFlags.Scale) != 0)
                outS[joint] = SampleVec3(scaleData, scaleMin[ti], scaleScale[ti], f, scaleFirst[ti], scaleLast[ti], scaleOffset[ti]);
        }
    }

    static Vector3 SampleVec3(ushort[] data, Vector3 min, Vector3 scale, float f, int first, int last, int offset)
    {
        int key; float t;
        if (f <= first) { key = offset; t = 0f; }
        else if (f >= last) { key = offset + (last - first); t = 0f; }
        else { int k = (int)f; t = f - k; key = offset + (k - first); }

        int o = key * 3;
        Vector3 v0 = new(min.x + data[o] * scale.x, min.y + data[o + 1] * scale.y, min.z + data[o + 2] * scale.z);
        if (t <= 0f) return v0;
        int o1 = o + 3;
        Vector3 v1 = new(min.x + data[o1] * scale.x, min.y + data[o1 + 1] * scale.y, min.z + data[o1 + 2] * scale.z);
        return new Vector3(v0.x + (v1.x - v0.x) * t, v0.y + (v1.y - v0.y) * t, v0.z + (v1.z - v0.z) * t);
    }

    static Quaternion SampleRotation(uint[] data, float f, int first, int last, int offset)
    {
        int key; float t;
        if (f <= first) { key = offset; t = 0f; }
        else if (f >= last) { key = offset + (last - first); t = 0f; }
        else { int k = (int)f; t = f - k; key = offset + (k - first); }

        Quaternion q0 = QuaternionCodec.Decode(data[key]);
        if (t <= 0f) return q0;
        Quaternion q1 = QuaternionCodec.Decode(data[key + 1]);
        return Quaternion.Slerp(q0, q1, t);
    }
}
