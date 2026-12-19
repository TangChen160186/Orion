using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orion.Editor;

/// <summary>
/// Project-level tag / layer tables (Unity's Tag Manager) and scene-visibility state shared by the Inspector,
/// the toolbar Layers menu and the Hierarchy search.
/// </summary>
public sealed partial class EditorApp
{
    public static readonly string[] DefaultTags = { "Untagged", "Respawn", "Finish", "EditorOnly" };
    public static readonly string[] DefaultLayers = { "Default", "TransparentFX", "Ignore Raycast", "Environment", "UI" };

    /// <summary>Tags available in the Inspector Tag dropdown (built-in + user-created, persisted in ProjectSettings.json).</summary>
    public readonly List<string> Tags = new(DefaultTags);
    /// <summary>Layers available in the Inspector Layer dropdown and the toolbar Layers menu.</summary>
    public readonly List<string> LayerNames = new(DefaultLayers);
    /// <summary>Layers temporarily hidden from the Scene view via the toolbar Layers menu (Unity-style scene visibility).</summary>
    public readonly HashSet<int> HiddenLayers = new();

    string ProjectSettingsPath => Path.Combine(ProjectRoot, "ProjectSettings", "ProjectSettings.json");

    public void LoadTagsAndLayers()
    {
        try
        {
            if (!File.Exists(ProjectSettingsPath)) return;
            var ps = JsonNode.Parse(File.ReadAllText(ProjectSettingsPath)) as JsonObject;
            if (ps?["tags"] is JsonArray ta)
            {
                Tags.Clear(); Tags.Add("Untagged");
                foreach (var t in ta) { var s = (string)t; if (!string.IsNullOrWhiteSpace(s) && !Tags.Contains(s)) Tags.Add(s); }
            }
            if (ps?["layers"] is JsonArray la)
            {
                LayerNames.Clear(); LayerNames.Add("Default");
                foreach (var t in la) { var s = (string)t; if (!string.IsNullOrWhiteSpace(s) && !LayerNames.Contains(s)) LayerNames.Add(s); }
            }
        }
        catch { }
    }

    public void SaveTagsAndLayers()
    {
        try
        {
            JsonObject ps = null;
            if (File.Exists(ProjectSettingsPath)) ps = JsonNode.Parse(File.ReadAllText(ProjectSettingsPath)) as JsonObject;
            ps ??= new JsonObject();
            var ta = new JsonArray(); foreach (var t in Tags) ta.Add(t); ps["tags"] = ta;
            var la = new JsonArray(); foreach (var l in LayerNames) la.Add(l); ps["layers"] = la;
            Directory.CreateDirectory(Path.GetDirectoryName(ProjectSettingsPath)!);
            File.WriteAllText(ProjectSettingsPath, ps.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public string AddTag(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return null;
        foreach (var t in Tags) if (string.Equals(t, name, StringComparison.OrdinalIgnoreCase)) return t;
        Tags.Add(name); SaveTagsAndLayers();
        return name;
    }

    public int AddLayer(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return -1;
        for (int i = 0; i < LayerNames.Count; i++) if (string.Equals(LayerNames[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        LayerNames.Add(name); SaveTagsAndLayers();
        return LayerNames.Count - 1;
    }

    public int IndexOfTag(string tag)
    {
        for (int i = 0; i < Tags.Count; i++) if (Tags[i] == tag) return i;
        return 0;
    }

    // ---- scene visibility (toolbar Layers menu)
    public bool IsLayerHidden(int layer) => HiddenLayers.Contains(layer);
    public void ToggleLayerVisibility(int layer) { if (!HiddenLayers.Add(layer)) HiddenLayers.Remove(layer); }
    public void ShowAllLayers() => HiddenLayers.Clear();
    /// <summary>Bit mask of the layers visible in the Scene view (hidden layers are cleared).</summary>
    public uint SceneLayerMask()
    {
        uint m = 0xFFFFFFFF;
        foreach (var h in HiddenLayers) if (h >= 0 && h < 32) m &= ~(1u << h);
        return m;
    }
}
