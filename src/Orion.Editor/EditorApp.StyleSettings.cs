using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orion.Editor;

/// <summary>
/// Editor style settings ("Preferences"): UI font size, accent colour and selection highlight colour.
/// Changes apply live to the whole editor through <see cref="Theme.ApplyStyle"/> and persist to Library/EditorSettings.json.
/// </summary>
public sealed partial class EditorApp
{
    public const int StyleFontMin = 10, StyleFontMax = 16;

    public int StyleFontSize { get; private set; } = Theme.DefaultFontSize;
    public Color StyleAccent { get; private set; } = Theme.DefaultAccent;
    public Color StyleSelection { get; private set; } = Theme.DefaultSelection;

    public bool StyleWindowOpen { get; private set; }
    /// <summary>Screen rect of the Editor Style window as drawn on the last frame.</summary>
    public Rect StyleWindowRect { get; set; }
    // window placement / dragging (used by the panel code in PanelsStyle.cs)
    public Vector2 StyleWindowPos;
    public bool StyleWindowPlaced;
    public bool StyleDragging;
    public Vector2 StyleDragOffset;
    bool _styleDirty;

    /// <summary>True for --capture / regression / demo runs: these never persist editor style or layout changes.</summary>
    public bool IsAutomationRun => _capturePath != null || _selfTest || _gizmoTest || _resizeTest || _dockTest || _demoDrag || _hierTest || _inputTest || _uiTest || _renderTest || _renderGolden || _demoUi >= 0;

    string StyleSettingsPath => Path.Combine(ProjectRoot, "Library", "EditorSettings.json");

    /// <summary>Loads Library/EditorSettings.json (when present) and applies the style to the theme.</summary>
    public void LoadEditorStyle()
    {
        StyleFontSize = Theme.DefaultFontSize;
        StyleAccent = Theme.DefaultAccent;
        StyleSelection = Theme.DefaultSelection;
        try
        {
            if (File.Exists(StyleSettingsPath) && JsonNode.Parse(File.ReadAllText(StyleSettingsPath)) is JsonObject o)
            {
                StyleFontSize = Mathf.Clamp(I(o, "fontSize", Theme.DefaultFontSize), StyleFontMin, StyleFontMax);
                if (o["accent"] is JsonArray a && a.Count >= 3) StyleAccent = new Color((float)a[0], (float)a[1], (float)a[2], 1f);
                if (o["selection"] is JsonArray s && s.Count >= 3) StyleSelection = new Color((float)s[0], (float)s[1], (float)s[2], 1f);
            }
        }
        catch { }
        StyleAccent = new Color(StyleAccent.r, StyleAccent.g, StyleAccent.b, 1f);
        StyleSelection = new Color(StyleSelection.r, StyleSelection.g, StyleSelection.b, 1f);
        Theme.ApplyStyle(StyleFontSize, StyleAccent, StyleSelection);
    }

    /// <summary>Writes the style settings (skipped for automation runs unless <paramref name="force"/> is set by tests).</summary>
    public void SaveEditorStyle(bool force = false)
    {
        if (!force && IsAutomationRun) return;
        try
        {
            static JsonArray Arr(Color c) => new JsonArray(c.r, c.g, c.b, 1f);
            var o = new JsonObject { ["fontSize"] = StyleFontSize, ["accent"] = Arr(StyleAccent), ["selection"] = Arr(StyleSelection) };
            Directory.CreateDirectory(Path.GetDirectoryName(StyleSettingsPath)!);
            File.WriteAllText(StyleSettingsPath, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    void ApplyEditorStyleLive()
    {
        Theme.ApplyStyle(StyleFontSize, StyleAccent, StyleSelection);
        _styleDirty = true;
    }

    public void SetEditorFontSize(int size)
    {
        size = Mathf.Clamp(size, StyleFontMin, StyleFontMax);
        if (size == StyleFontSize) return;
        StyleFontSize = size;
        ApplyEditorStyleLive();
    }

    public void SetStyleAccent(Color c)
    {
        c.a = 1f;
        if (MathF.Abs(c.r - StyleAccent.r) < 1e-4f && MathF.Abs(c.g - StyleAccent.g) < 1e-4f && MathF.Abs(c.b - StyleAccent.b) < 1e-4f) return;
        StyleAccent = c;
        ApplyEditorStyleLive();
    }

    public void SetStyleSelection(Color c)
    {
        c.a = 1f;
        if (MathF.Abs(c.r - StyleSelection.r) < 1e-4f && MathF.Abs(c.g - StyleSelection.g) < 1e-4f && MathF.Abs(c.b - StyleSelection.b) < 1e-4f) return;
        StyleSelection = c;
        ApplyEditorStyleLive();
    }

    /// <summary>Applies an accent preset and derives a matching selection highlight colour.</summary>
    public void ApplyAccentPreset(Color accent)
    {
        accent.a = 1f;
        StyleAccent = accent;
        StyleSelection = Theme.SelectionFromAccent(accent);
        ApplyEditorStyleLive();
    }

    public void ResetEditorStyle()
    {
        StyleFontSize = Theme.DefaultFontSize;
        StyleAccent = Theme.DefaultAccent;
        StyleSelection = Theme.DefaultSelection;
        ApplyEditorStyleLive();
    }

    public void OpenEditorStyle()
    {
        StyleWindowOpen = true;
        StyleWindowPlaced = false; // centre on next draw
        StyleDragging = false;
        _styleDirty = false;
    }

    public void CloseEditorStyle()
    {
        if (!StyleWindowOpen) return;
        StyleWindowOpen = false;
        StyleDragging = false;
        _styleDirty = false;
        SaveEditorStyle();
    }

    public void ToggleEditorStyle() { if (StyleWindowOpen) CloseEditorStyle(); else OpenEditorStyle(); }
}
