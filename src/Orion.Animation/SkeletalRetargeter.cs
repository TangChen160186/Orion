using Orion.AnimationCore;

namespace Orion.Animation;

/// <summary>Engine-side clip retargeting: bakes a skeletal clip authored for a source model into a new clip for a target
/// model's skeleton using <see cref="PoseRetargeter"/> (rest-pose-relative model-space rotation deltas, scaled
/// translation deltas). The returned clip uses target joint paths and can be saved as a `.anim` asset or played
/// directly on the target Animator.</summary>
public static class SkeletalRetargeter
{
    public static AnimationClipData RetargetClip(AnimationClipData sourceClip, SkeletalRig sourceRig, SkeletalRig targetRig,
        float? translationScale = null, float sampleRate = 0f, IReadOnlyDictionary<string, string> boneOverrides = null, string clipName = null)
    {
        if (sourceClip == null || sourceRig == null || targetRig == null || !sourceClip.HasSkeletonTracks) return null;
        var compiled = sourceRig.GetOrCompile(sourceClip, null);
        if (compiled == null || compiled.Duration <= 0f) return null;

        var map = SkeletonRetargetMap.BuildByName(sourceRig.Skeleton, targetRig.Skeleton, boneOverrides);
        var retargeter = new PoseRetargeter(sourceRig.Skeleton, targetRig.Skeleton, map, translationScale);
        float sr = sampleRate > 0f ? sampleRate : MathF.Max(1f, sourceClip.SampleRate > 0f ? sourceClip.SampleRate : 30f);
        float duration = sourceClip.Length;
        int frames = Math.Max(2, (int)MathF.Ceiling(duration * sr) + 1);

        int sn = sourceRig.JointCount, tn = targetRig.JointCount;
        var srcPose = new LocalPose(sn);
        var dstPose = new LocalPose(tn);
        var rotFrames = new Quaternion[frames][];
        var transFrames = new Vector3[frames][];
        var times = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            float t = frames == 1 ? 0f : duration * f / (frames - 1);
            times[f] = t;
            srcPose.CopyFrom(sourceRig.Skeleton.RestPose);
            SamplingJob.Run(compiled, MathF.Min(t, compiled.Duration), srcPose);
            retargeter.Retarget(srcPose, dstPose);
            rotFrames[f] = (Quaternion[])dstPose.Rotations.Clone();
            transFrames[f] = (Vector3[])dstPose.Translations.Clone();
        }

        var result = new AnimationClipData
        {
            Name = clipName ?? (sourceClip.Name + " (Retargeted)"),
            SampleRate = sr,
            Loop = sourceClip.Loop,
        };
        var targetRest = targetRig.Skeleton.RestPose;
        for (int j = 0; j < tn; j++)
        {
            if (j >= map.TargetToSource.Length || map.TargetToSource[j] < 0) continue;
            string path = targetRig.Skeleton.GetJointPath(j);
            // Always export rotations (the primary retargeted channel) for mapped joints.
            var rotTrack = new SkeletonTrack { Path = path, Target = SkeletonTrackTarget.Rotation, Interpolation = SkeletonInterpolation.Linear };
            for (int f = 0; f < frames; f++)
            {
                var q = rotFrames[f][j];
                rotTrack.Times.Add(times[f]);
                rotTrack.Values.Add(new Vector4(q.x, q.y, q.z, q.w));
            }
            result.SkeletonTracks.Add(rotTrack);

            // Translation only when the retargeted pose actually moves away from rest (root motion, hip bob, ...).
            bool moves = false;
            Vector3 restT = targetRest.Translations[j];
            for (int f = 0; f < frames && !moves; f++)
                if ((transFrames[f][j] - restT).sqrMagnitude > 1e-8f) moves = true;
            if (moves)
            {
                var transTrack = new SkeletonTrack { Path = path, Target = SkeletonTrackTarget.Translation, Interpolation = SkeletonInterpolation.Linear };
                for (int f = 0; f < frames; f++)
                {
                    var v = transFrames[f][j];
                    transTrack.Times.Add(times[f]);
                    transTrack.Values.Add(new Vector4(v.x, v.y, v.z, 0f));
                }
                result.SkeletonTracks.Add(transTrack);
            }
        }
        foreach (var ev in sourceClip.Events) result.Events.Add(new AnimationClipEvent(ev.Time, ev.Name));
        return result;
    }
}
