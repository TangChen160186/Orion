using Orion.Assets;

namespace Orion.Animation;

/// <summary>Samples a clip's MorphTracks (by target name) into the SkinnedMeshRenderer.MorphWeights of the same
/// GameObject. The renderer uploads those weights with the object uniforms and the vertex shaders add the morph
/// deltas before skinning.</summary>
public static class MorphTrackApplier
{
    public static bool Apply(GameObject owner, AnimationClipData clip, float timeSeconds)
    {
        if (owner == null || clip == null || clip.MorphTracks.Count == 0) return false;
        var smr = owner.GetComponent<SkinnedMeshRenderer>();
        if (smr == null || string.IsNullOrEmpty(smr.ModelGuid)) return false;
        var model = AssetDatabase.LoadModel(smr.ModelGuid);
        if (model == null || model.Mesh == null || model.Mesh.MorphTargets.Count == 0) return false;
        var morphs = model.Mesh.MorphTargets;
        var weights = smr.MorphWeights;
        if (weights == null || weights.Length != morphs.Count)
        {
            var nw = new float[morphs.Count];
            if (weights != null) Array.Copy(weights, nw, Math.Min(weights.Length, nw.Length));
            smr.MorphWeights = nw;
            weights = nw;
        }
        bool any = false;
        for (int ti = 0; ti < clip.MorphTracks.Count; ti++)
        {
            var track = clip.MorphTracks[ti];
            if (track == null || string.IsNullOrEmpty(track.Target)) continue;
            for (int m = 0; m < morphs.Count; m++)
            {
                if (morphs[m].Name != track.Target) continue;
                weights[m] = track.Evaluate(timeSeconds);
                any = true;
                break;
            }
        }
        return any;
    }

    /// <summary>Ensures the component has a weights array matching the model's morph target count (zeros for new entries).</summary>
    public static void EnsureWeightArray(SkinnedMeshRenderer smr, ModelAsset model)
    {
        if (smr == null || model == null || model.Mesh == null) return;
        int count = model.Mesh.MorphTargets.Count;
        var w = smr.MorphWeights;
        if (w != null && w.Length == count) return;
        var nw = new float[count];
        if (w != null) Array.Copy(w, nw, Math.Min(w.Length, count));
        smr.MorphWeights = nw;
    }
}
