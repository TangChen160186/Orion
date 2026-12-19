using Orion.AnimationCore;
using CoreAnimation = Orion.AnimationCore.Animation;

namespace Orion.Animation;

/// <summary>
/// Bridges the engine clip format (<see cref="AnimationClipData"/> with imported glTF skeletal tracks) and the
/// OZZ-style offline compiler in <see cref="Orion.AnimationCore"/>. Each engine track becomes one raw channel evaluated
/// through its keyframe evaluator (linear / step / cubic spline); the builder bakes them at a fixed frame rate and
/// compresses them.
/// </summary>
public static class SkeletalClipCompiler
{
    public static CoreAnimation Compile(AnimationClipData clip, IReadOnlyDictionary<string, int> pathToJoint, float sampleRate = 0f)
    {
        if (clip == null || pathToJoint == null || clip.SkeletonTracks.Count == 0) return null;

        var byJoint = new Dictionary<int, RawJointTrack>();
        foreach (var track in clip.SkeletonTracks)
        {
            if (track == null || track.Times.Count == 0 || string.IsNullOrEmpty(track.Path)) continue;
            if (!pathToJoint.TryGetValue(track.Path, out int joint) || joint < 0) continue;
            if (!byJoint.TryGetValue(joint, out var rt)) { rt = new RawJointTrack { Joint = joint }; byJoint[joint] = rt; }
            var t = track;
            switch (t.Target)
            {
                case SkeletonTrackTarget.Translation:
                    rt.Translation = new RawChannel(false, time => { var v = t.EvaluateVector(time); return new Vector4(v.x, v.y, v.z, 0f); });
                    break;
                case SkeletonTrackTarget.Rotation:
                    rt.Rotation = new RawChannel(true, time => { var q = t.EvaluateRotation(time); return new Vector4(q.x, q.y, q.z, q.w); });
                    break;
                case SkeletonTrackTarget.Scale:
                    rt.Scale = new RawChannel(false, time => { var v = t.EvaluateVector(time); return new Vector4(v.x, v.y, v.z, 0f); });
                    break;
            }
        }
        if (byJoint.Count == 0) return null;

        float rate = sampleRate > 0f ? sampleRate : (clip.SampleRate > 0.5f ? clip.SampleRate : 30f);
        rate = Mathf.Clamp(rate, 15f, 120f);
        var raw = new RawAnimation { Name = clip.Name, Duration = clip.Length };
        raw.Tracks.AddRange(byJoint.Values);
        return AnimationBuilder.Build(raw, rate);
    }
}
