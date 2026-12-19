using Orion.AnimationCore;

namespace Orion.Animation;

public struct RootMotionState
{
    public Vector3 Position;
    public Quaternion Rotation;
    public bool HasPrevious;
}

/// <summary>
/// Root motion extraction for skeletal playback. The skeleton root joint (joint 0 of the "Skeleton" hierarchy, e.g.
/// "RootNode") is treated as the motion root: each frame the delta of its local pose is applied to the Animator's
/// GameObject Transform and the joint is pinned to its rest pose so the mesh does not double-apply the motion.
/// The delta is expressed in the parent space of the Animator root (local position is rotated/scaled by the root
/// transform, like Unity's Apply Root Motion).
/// </summary>
public static class RootMotion
{
    public static void Apply(Transform root, Skeleton skeleton, LocalPose pose, bool apply, ref RootMotionState state)
    {
        if (!apply || root == null || skeleton == null || pose == null || skeleton.JointCount == 0 || pose.JointCount != skeleton.JointCount)
        {
            state.HasPrevious = false;
            return;
        }
        int j = 0;
        if (skeleton.Parents[j] >= 0) { state.HasPrevious = false; return; }
        Vector3 curPos = pose.Translations[j];
        Quaternion curRot = pose.Rotations[j];
        if (state.HasPrevious)
        {
            Vector3 dPos = curPos - state.Position;
            Quaternion dRot = (state.Rotation.Inverse() * curRot).normalized;
            root.LocalPosition = root.LocalPosition + root.LocalRotation * Vector3.Scale(root.LocalScale, dPos);
            root.LocalRotation = (root.LocalRotation * dRot).normalized;
        }
        state.Position = curPos;
        state.Rotation = curRot;
        state.HasPrevious = true;
        var rest = skeleton.RestPose;
        pose.Translations[j] = rest.Translations[j];
        pose.Rotations[j] = rest.Rotations[j];
        pose.Scales[j] = rest.Scales[j];
    }
}

/// <summary>Fires <see cref="AnimationClipEvent"/> callbacks when playback advances across their time.</summary>
public static class AnimationEventDispatch
{
    /// <summary>Fires clip events crossed while playback advanced from <paramref name="prevTime"/> to <paramref name="nextTime"/> (seconds).
    /// When <paramref name="wrapped"/> is true the playback looped from the end back to the start in this step.</summary>
    public static void FireClipEvents(AnimationClipData clip, float prevTime, float nextTime, bool wrapped, Action<string> fire)
    {
        if (clip == null || clip.Events.Count == 0 || fire == null) return;
        var events = clip.Events;
        const float eps = 1e-4f;
        if (wrapped)
        {
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                if (ev.Time > prevTime + eps || ev.Time <= nextTime + eps) fire(ev.Name);
            }
        }
        else if (nextTime > prevTime)
        {
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                if (ev.Time > prevTime + eps && ev.Time <= nextTime + eps) fire(ev.Name);
            }
        }
    }

    /// <summary>Normalized-time variant used by state machine states (all clips of a state share the 0..1 cycle phase).</summary>
    public static void FireNormalizedEvents(AnimationClipData clip, float duration, float prevNorm, float nextNorm, bool wrapped, Action<string> fire)
    {
        if (clip == null || clip.Events.Count == 0 || fire == null || duration <= 1e-6f) return;
        var events = clip.Events;
        const float eps = 1e-5f;
        if (wrapped)
        {
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                float t = ev.Time / duration;
                if (t > prevNorm + eps || t <= nextNorm + eps) fire(ev.Name);
            }
        }
        else if (nextNorm > prevNorm)
        {
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                float t = ev.Time / duration;
                if (t > prevNorm + eps && t <= nextNorm + eps) fire(ev.Name);
            }
        }
    }
}
