using System.Text.Json.Nodes;
using Orion;
using Orion.Animation;
using Orion.Assets;

namespace Orion.AnimationCore.Tests;

internal static class MorphTests
{
    static void Check(bool cond, string name) => Program._check(cond, name);
    static void Section(string name) => Console.WriteLine("== " + name + " ==");

    public static void Run()
    {
        Section("Morph targets: glTF import + MorphTrack data + runtime applier");
        // ---- MorphTrack curve semantics / JSON / Clone
        var track = new MorphTrack { Target = "Angry" };
        track.Times.AddRange(new[] { 0f, 1f });
        track.Values.AddRange(new[] { 0f, 1f });
        var clip = new AnimationClipData { Name = "MorphCurve", Loop = true };
        clip.MorphTracks.Add(track);
        bool evalOk = MathF.Abs(track.Evaluate(-1f)) < 1e-5f && MathF.Abs(track.Evaluate(0.5f) - 0.5f) < 1e-4f && MathF.Abs(track.Evaluate(2f) - 1f) < 1e-5f;
        Check(evalOk && MathF.Abs(clip.Length - 1f) < 1e-4f, $"MorphTrack evaluates linearly with clamping and contributes to clip length (mid {track.Evaluate(0.5f):F2})");
        string json = clip.ToJson().ToJsonString();
        var back = AnimationClipData.FromJson(JsonNode.Parse(json).AsObject());
        var clone = clip.Clone();
        bool copyOk = back.MorphTracks.Count == 1 && back.MorphTracks[0].Target == "Angry" && back.MorphTracks[0].Times.Count == 2
            && MathF.Abs(back.MorphTracks[0].Evaluate(0.25f) - 0.25f) < 1e-4f && clone.MorphTracks.Count == 1 && MathF.Abs(clone.MorphTracks[0].Evaluate(0.75f) - 0.75f) < 1e-4f;
        Check(copyOk, "MorphTracks survive JSON serialization and Clone");

        // ---- Direct glTF import of the real robot asset (has 3 named face morph targets + weight channels in every clip)
        string glb = Path.Combine(Program.RepoRoot, "Assets/Models/RobotExpressive/RobotExpressive.glb");
        var import = GltfImporter.Import(glb, "RobotMorphTest");
        var mesh = import.Mesh;
        int vc = mesh.Vertices.Length;
        bool namesOk = mesh.MorphTargets.Count == 3 && mesh.MorphTargets[0].Name == "Angry" && mesh.MorphTargets[1].Name == "Surprised" && mesh.MorphTargets[2].Name == "Sad";
        bool deltasOk = namesOk && true;
        if (namesOk)
        {
            foreach (var mt in mesh.MorphTargets)
            {
                if (mt.PositionDeltas.Length != vc || mt.NormalDeltas.Length != vc) deltasOk = false;
                int nonZero = 0;
                for (int i = 0; i < vc; i++) if (mt.PositionDeltas[i].sqrMagnitude > 1e-8f) nonZero++;
                if (nonZero == 0) deltasOk = false;
            }
        }
        Check(namesOk && deltasOk, $"glTF importer reads named morph targets with per-vertex position/normal deltas (3 targets, {vc} vertices, non-zero deltas)");
        var idle = import.Clips.FirstOrDefault(c => c.Name == "Idle");
        bool tracksOk = idle != null && idle.MorphTracks.Count == 3 && idle.MorphTracks.Any(t => t.Target == "Angry" && t.Times.Count > 0)
            && idle.MorphTracks.All(t => t.Times.Count == t.Values.Count && t.Times.Count > 0)
            && idle.MorphTracks.Any(t => t.Target == "Surprised") && idle.MorphTracks.Any(t => t.Target == "Sad");
        var walk = import.Clips.FirstOrDefault(c => c.Name == "Walking");
        Check(tracksOk && walk != null && walk.MorphTracks.Count == 3 && import.SkippedChannels == 0,
            $"glTF weight animation channels become clip MorphTracks (Idle tracks: {idle?.MorphTracks.Count}, skipped channels: {import.SkippedChannels})");
        if (idle != null && idle.MorphTracks.Count > 0)
        {
            var ang = idle.MorphTracks.FirstOrDefault(t => t.Target == "Angry");
            Check(ang != null && ang.Times.Count >= 2 && ang.Times[^1] > 0.5f, $"Idle morph track is sampled over the whole clip (Angry keys: {ang?.Times.Count}, last t {ang?.Times[^1]:F2}s)");
        }

        // ---- Full engine path in a temporary project: import -> artifacts (v2 with morphs) -> clip asset -> MorphTrackApplier
        string tempRoot = Path.Combine(Path.GetTempPath(), "orion-morph-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempRoot, "Assets"));
        try
        {
            File.Copy(glb, Path.Combine(tempRoot, "Assets/Robot.glb"));
            AssetDatabase.Initialize(tempRoot);
            var modelEntry = AssetDatabase.Entries.FirstOrDefault(e => e.Kind == AssetKind.Model && e.FileName == "Robot.glb");
            var loadedModel = modelEntry != null ? AssetDatabase.LoadModel(modelEntry.Guid) : null;
            string morphClipName = "Idle";
            var loadedClipEntry = modelEntry != null ? AssetDatabase.GetEntry(AssetDatabase.GeneratedClipGuid(modelEntry.Guid, morphClipName)) : null;
            var loadedClip = loadedClipEntry != null ? AssetDatabase.LoadClip(loadedClipEntry.Guid) : null;
            Check(loadedModel != null && loadedModel.Mesh.MorphTargets.Count == 3 && loadedClip != null && loadedClip.MorphTracks.Count == 3,
                "artifact pipeline persists morph targets and generated clip MorphTracks through save/load");
            if (loadedModel != null && loadedClip != null)
            {
                var go = new Scene().CreateGameObject("MorphActor");
                var smr = go.AddComponent<SkinnedMeshRenderer>(); smr.ModelGuid = modelEntry.Guid;
                // RobotExpressive's weight tracks are constant zero in the source asset; drive a synthetic key value to observe the applier.
                var activeTrack = loadedClip.MorphTracks.First(t => t.Target == "Angry");
                int peak = 0;
                if (activeTrack.Values.Count > 0) { activeTrack.Values[0] = 0.75f; if (activeTrack.Values.Count > 1) activeTrack.Values[1] = 0.75f; }
                float sampleTime = activeTrack.Times.Count > 0 ? activeTrack.Times[0] : 0f;
                bool applied = MorphTrackApplier.Apply(go, loadedClip, sampleTime);
                var w = smr.MorphWeights;
                int angIdx = loadedModel.Mesh.MorphTargets.FindIndex(m => m.Name == activeTrack.Target);
                bool ok = applied && w != null && w.Length == 3 && angIdx >= 0 && MathF.Abs(w[angIdx] - activeTrack.Evaluate(sampleTime)) < 1e-4f && MathF.Abs(w[angIdx]) > 0.05f;
                Check(ok, $"MorphTrackApplier writes sampled morph weights into SkinnedMeshRenderer.MorphWeights ({activeTrack.Target} {w?[Math.Max(0, angIdx)]:F3} vs {activeTrack.Evaluate(sampleTime):F3} in '{morphClipName}')");

                // SkinnedMeshRenderer.MorphWeights scene serialization round trip
                var scene = new Scene();
                var actor = scene.CreateGameObject("Actor");
                var s2 = actor.AddComponent<SkinnedMeshRenderer>(); s2.ModelGuid = modelEntry.Guid; s2.MorphWeights = new[] { 0.25f, 0.5f, 0.75f };
                var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), null);
                var s3 = loaded?.Find("Actor")?.GetComponent<SkinnedMeshRenderer>();
                Check(s3 != null && s3.MorphWeights != null && s3.MorphWeights.Length == 3 && MathF.Abs(s3.MorphWeights[1] - 0.5f) < 1e-5f && MathF.Abs(s3.MorphWeights[2] - 0.75f) < 1e-5f,
                    "SceneSerializer round trips SkinnedMeshRenderer.MorphWeights");
            }
        }
        finally
        {
            AssetDatabase.Shutdown();
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }
}
