namespace Orion.AnimationCore;

public sealed class AnimationBuildSettings
{
    /// <summary>Fixed bake frame rate. Every frame is 1/SampleRate apart; default 30 Hz (same default as ozz-animation).</summary>
    public float SampleRate = 30f;
    /// <summary>Absolute per-component tolerance used to detect constant/static translation keys (world/local units).</summary>
    public float VectorTolerance = 1e-4f;
    /// <summary>Absolute per-component tolerance used to detect constant/static scale keys.</summary>
    public float ScaleTolerance = 1e-4f;
}

/// <summary>
/// Offline animation compiler (the "offline" half of the library, like ozz-animation's offline toolchain):
///   1. resamples raw channels at a fixed frame rate so the runtime can index frames by time without searching keys,
///   2. quantizes rotations to 32-bit smallest-three quaternions and translation/scale to 16-bit range-quantized vectors,
///   3. trims constant channels to a single key and removes leading/trailing static frames while keeping interpolation
///      exact (the frame before the first change and the frame at the start of the trailing run are retained).
/// </summary>
public static class AnimationBuilder
{
    public static Animation Build(RawAnimation raw, float sampleRate = 30f)
        => Build(raw, new AnimationBuildSettings { SampleRate = sampleRate });

    public static Animation Build(RawAnimation raw, AnimationBuildSettings settings)
    {
        if (raw == null) throw new ArgumentNullException(nameof(raw));
        settings ??= new AnimationBuildSettings();
        float duration = MathF.Max(raw.Duration, 1e-4f);
        float rate = settings.SampleRate > 1e-3f ? settings.SampleRate : 30f;
        int frameCount = Math.Max(2, (int)MathF.Round(duration * rate) + 1);
        float frameStep = duration / (frameCount - 1);

        var tracks = new List<RawJointTrack>();
        foreach (var t in raw.Tracks)
        {
            if (t == null || t.Joint < 0) continue;
            if (t.Translation == null && t.Rotation == null && t.Scale == null) continue;
            tracks.Add(t);
        }
        tracks.Sort((a, b) => a.Joint.CompareTo(b.Joint));
        for (int i = 1; i < tracks.Count; i++)
            if (tracks[i].Joint == tracks[i - 1].Joint)
                throw new ArgumentException($"Duplicate raw track for joint {tracks[i].Joint}; put all channels of a joint into one RawJointTrack.", nameof(raw));

        int tc = tracks.Count;
        var trackJoint = new int[tc];
        var flags = new AnimationTrackFlags[tc];
        var transOffset = new int[tc]; var transFirst = new int[tc]; var transLast = new int[tc];
        var transMin = new Vector3[tc]; var transScale = new Vector3[tc];
        var rotOffset = new int[tc]; var rotFirst = new int[tc]; var rotLast = new int[tc];
        var scaleOffset = new int[tc]; var scaleFirst = new int[tc]; var scaleLast = new int[tc];
        var scaleMin = new Vector3[tc]; var scaleScale = new Vector3[tc];
        var rotData = new List<uint>();
        var transData = new List<ushort>();
        var scaleData = new List<ushort>();
        long rawBytes = 0;
        int maxJoint = -1;

        var qFrames = new Quaternion[frameCount];
        var qEncoded = new uint[frameCount];
        var vFrames = new Vector3[frameCount];

        for (int ti = 0; ti < tc; ti++)
        {
            var tr = tracks[ti];
            trackJoint[ti] = tr.Joint;
            if (tr.Joint > maxJoint) maxJoint = tr.Joint;
            var f = AnimationTrackFlags.None;

            if (tr.Rotation != null)
            {
                for (int i = 0; i < frameCount; i++)
                {
                    Vector4 v = tr.Rotation.Evaluate(i * frameStep);
                    qFrames[i] = new Quaternion(v.x, v.y, v.z, v.w).normalized;
                    qEncoded[i] = QuaternionCodec.Encode(qFrames[i]);
                }
                rawBytes += (long)frameCount * 16;
                bool constant = ProcessRotation(qEncoded, frameCount, rotData, out int off, out int first, out int last);
                rotOffset[ti] = off; rotFirst[ti] = first; rotLast[ti] = last;
                f |= AnimationTrackFlags.Rotation | (constant ? AnimationTrackFlags.RotationConstant : 0);
            }

            if (tr.Translation != null)
            {
                for (int i = 0; i < frameCount; i++)
                {
                    Vector4 v = tr.Translation.Evaluate(i * frameStep);
                    vFrames[i] = new Vector3(v.x, v.y, v.z);
                }
                rawBytes += (long)frameCount * 12;
                bool constant = ProcessVector3(vFrames, frameCount, settings.VectorTolerance, transData, out int off, out int first, out int last, out var min, out var sc);
                transOffset[ti] = off; transFirst[ti] = first; transLast[ti] = last; transMin[ti] = min; transScale[ti] = sc;
                f |= AnimationTrackFlags.Translation | (constant ? AnimationTrackFlags.TranslationConstant : 0);
            }

            if (tr.Scale != null)
            {
                for (int i = 0; i < frameCount; i++)
                {
                    Vector4 v = tr.Scale.Evaluate(i * frameStep);
                    vFrames[i] = new Vector3(v.x, v.y, v.z);
                }
                rawBytes += (long)frameCount * 12;
                bool constant = ProcessVector3(vFrames, frameCount, settings.ScaleTolerance, scaleData, out int off, out int first, out int last, out var min, out var sc);
                scaleOffset[ti] = off; scaleFirst[ti] = first; scaleLast[ti] = last; scaleMin[ti] = min; scaleScale[ti] = sc;
                f |= AnimationTrackFlags.Scale | (constant ? AnimationTrackFlags.ScaleConstant : 0);
            }

            flags[ti] = f;
        }

        return new Animation(raw.Name ?? "", duration, frameCount, maxJoint, rawBytes,
            trackJoint, flags,
            transOffset, transFirst, transLast, transMin, transScale, transData.ToArray(),
            rotOffset, rotFirst, rotLast, rotData.ToArray(),
            scaleOffset, scaleFirst, scaleLast, scaleMin, scaleScale, scaleData.ToArray());
    }

    static bool ProcessRotation(uint[] keys, int frameCount, List<uint> data, out int offset, out int first, out int last)
    {
        offset = data.Count;
        uint k0 = keys[0];
        bool allSame = true;
        for (int i = 1; i < frameCount; i++) if (keys[i] != k0) { allSame = false; break; }
        if (allSame)
        {
            first = 0; last = 0;
            data.Add(k0);
            return true;
        }
        first = 0;
        while (first + 1 < frameCount && keys[first + 1] == k0) first++;
        last = frameCount - 1;
        uint kLast = keys[frameCount - 1];
        while (last - 1 > first && keys[last - 1] == kLast) last--;
        for (int i = first; i <= last; i++) data.Add(keys[i]);
        return false;
    }

    static bool ProcessVector3(Vector3[] frames, int frameCount, float tolerance, List<ushort> data,
        out int offset, out int first, out int last, out Vector3 min, out Vector3 scale)
    {
        offset = data.Count / 3;
        if (tolerance < 0f) tolerance = 0f;
        Vector3 v0 = frames[0];
        Vector3 vLast = frames[frameCount - 1];
        bool allSame = true;
        for (int i = 1; i < frameCount; i++) if (!VecEquals(frames[i], v0, tolerance)) { allSame = false; break; }
        if (allSame)
        {
            first = 0; last = 0; min = v0; scale = Vector3.zero;
            data.Add(0); data.Add(0); data.Add(0);
            return true;
        }
        first = 0;
        while (first + 1 < frameCount && VecEquals(frames[first + 1], v0, tolerance)) first++;
        last = frameCount - 1;
        while (last - 1 > first && VecEquals(frames[last - 1], vLast, tolerance)) last--;

        min = frames[first];
        Vector3 max = frames[first];
        for (int i = first + 1; i <= last; i++)
        {
            Vector3 v = frames[i];
            if (v.x < min.x) min.x = v.x; else if (v.x > max.x) max.x = v.x;
            if (v.y < min.y) min.y = v.y; else if (v.y > max.y) max.y = v.y;
            if (v.z < min.z) min.z = v.z; else if (v.z > max.z) max.z = v.z;
        }
        Vector3 range = max - min;
        scale = new Vector3(range.x / 65535f, range.y / 65535f, range.z / 65535f);
        float ix = scale.x > 1e-12f ? 1f / scale.x : 0f;
        float iy = scale.y > 1e-12f ? 1f / scale.y : 0f;
        float iz = scale.z > 1e-12f ? 1f / scale.z : 0f;
        for (int i = first; i <= last; i++)
        {
            Vector3 v = frames[i];
            data.Add(Quantize((v.x - min.x) * ix));
            data.Add(Quantize((v.y - min.y) * iy));
            data.Add(Quantize((v.z - min.z) * iz));
        }
        return false;
    }

    static bool VecEquals(Vector3 a, Vector3 b, float tolerance)
        => MathF.Abs(a.x - b.x) <= tolerance && MathF.Abs(a.y - b.y) <= tolerance && MathF.Abs(a.z - b.z) <= tolerance;

    static ushort Quantize(float normalized)
    {
        int q = (int)MathF.Round(normalized);
        if (q < 0) q = 0; else if (q > 65535) q = 65535;
        return (ushort)q;
    }
}
