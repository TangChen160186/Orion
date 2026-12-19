using System.Linq;
using Orion.Assets;
using Orion.Rendering;
using Orion.UI;

namespace Orion.Editor;

public static partial class Panels
{
    static readonly string[] DebugViewNames = { "Off", "Albedo", "Normal", "Roughness", "Metallic", "Ambient Occlusion", "Emission", "Lighting Only" };

    /// <summary>Rendering Debugger panel: quality tier selector (RenderPipelineAsset), Rendering Debugger view modes, post-process
    /// toggles (TAA / SSR / Auto Exposure / LUT) and live render statistics of the Scene / Game views.</summary>
    public static void DrawDebuggerPanel(EditorApp app, Rect r)
    {
        PanelFrame(r, Theme.BgPanel);
        var body = new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2);
        D.Rect(body, Theme.BgPanel);
        float pad = 10f, y = body.y + 8f;
        float w = body.width - pad * 2;
        float scroll = Gui.BeginScroll("dbg-panel", body, 640);
        y -= scroll;
        var In = Gui.In;

        void Header(string text)
        {
            Gui.LabelClipped(new Rect(body.x + pad, y, w, 18), text, Theme.TextDim, TextAlign.Left, 11);
            D.Rect(new Rect(body.x + pad, y + 18, w, 1), Theme.Border);
            y += 25;
        }

        // ---- title + stats
        Gui.LabelClipped(new Rect(body.x + pad, y, w, 20), "Rendering Debugger", Color.white, TextAlign.Left, 13);
        y += 24;
        var sr = app.SceneResult;
        if (sr != null)
        {
            string stats = $"{sr.Width}x{sr.Height}  |  passes {sr.PassesExecuted}  draws {sr.DrawCalls}  objects {sr.VisibleObjects}  lights {sr.Lights}";
            Gui.LabelClipped(new Rect(body.x + pad, y, w, 16), stats, Theme.TextDim, TextAlign.Left, 10);
            y += 16;
            string stats2 = $"instanced groups {sr.InstancedGroups}  saved draws {sr.SavedDrawCalls}  indirect slots {sr.OcclusionTested}  gpu {sr.LastGpuTimeMs:F2} ms";
            Gui.LabelClipped(new Rect(body.x + pad, y, w, 16), stats2, Theme.TextDim, TextAlign.Left, 10);
            y += 20;
        }

        // ---- quality tier (RenderPipelineAsset)
        Header("QUALITY PIPELINE");
        var pipeline = app.LoadPipelineAsset();
        if (pipeline != null && pipeline.Levels.Count > 0)
        {
            var names = pipeline.Levels.Select(l => l.Name).ToArray();
            Gui.LabelClipped(new Rect(body.x + pad, y, 70, 20), "Quality", Theme.Text, TextAlign.Left, 11);
            int qi = Gui.Dropdown(new Rect(body.x + pad + 74, y, 150, 20), names, Mathf.Clamp(app.QualityLevel, 0, names.Length - 1), 0, "dbg/quality");
            if (qi != Mathf.Clamp(app.QualityLevel, 0, names.Length - 1)) app.QualityLevel = qi;
            var q = pipeline.LevelAt(app.QualityLevel);
            Gui.LabelClipped(new Rect(body.x + pad + 234, y, w - 234, 20), $"shadows {q.ShadowResolution} / {q.CascadeCount} casc  |  SSAO {(q.Ssao ? "on" : "off")}  TAA {(q.Taa ? "on" : "off")}  SSR {(q.Ssr ? "on" : "off")}", Theme.TextDim, TextAlign.Left, 10);
            y += 26;
        }
        else
        {
            Gui.LabelClipped(new Rect(body.x + pad, y, w, 18), "No RenderPipelineAsset assigned", Theme.TextDim, TextAlign.Left, 11);
            y += 24;
        }

        // ---- debug views
        Header("VIEW MODE (Rendering Debugger)");
        for (int i = 0; i < DebugViewNames.Length; i++)
        {
            int col = i % 2, row = i / 2;
            var br = new Rect(body.x + pad + col * (w * 0.5f + 2), y + row * 24, w * 0.5f - 4, 20);
            if (Gui.Button(br, DebugViewNames[i], app.SceneDebugView == i, ButtonStyle.Flat, "dbg/view-" + i)) app.SceneDebugView = i;
        }
        y += ((DebugViewNames.Length + 1) / 2) * 24 + 6;

        // ---- post processing toggles
        Header("POST PROCESSING (scene)");
        void ToggleRow(string id, string label, ref bool value)
        {
            bool v = value;
            if (Gui.Toggle(new Rect(body.x + pad, y + 2, 16, 16), ref v, id)) { value = v; app.Scene.MarkChanged(); }
            Gui.LabelClipped(new Rect(body.x + pad + 24, y, w - 24, 20), label, Theme.Text, TextAlign.Left, 11);
            y += 24;
        }
        ToggleRow("dbg/taa", "Temporal Anti-Aliasing (TAA)", ref app.Scene.Lighting.Taa);
        ToggleRow("dbg/ssr", "Screen-Space Reflections (SSR)", ref app.Scene.Lighting.Ssr);
        ToggleRow("dbg/ae", "Automatic Exposure (histogram)", ref app.Scene.Lighting.AutoExposure);
        // LUT selector
        {
            var luts = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Texture && e.Extension == ".cube").OrderBy(e => e.Name).ToList();
            var names = new List<string> { "None" };
            names.AddRange(luts.Select(l => l.Name));
            int cur = 0;
            for (int i = 0; i < luts.Count; i++) if (luts[i].Guid == app.Scene.Lighting.LutGuid) cur = i + 1;
            Gui.LabelClipped(new Rect(body.x + pad, y, 86, 20), "3D LUT", Theme.Text, TextAlign.Left, 11);
            int ni = Gui.Dropdown(new Rect(body.x + pad + 90, y, 160, 20), names.ToArray(), cur, 0, "dbg/lut");
            if (ni != cur)
            {
                app.Scene.Lighting.LutGuid = ni <= 0 ? "" : luts[ni - 1].Guid;
                app.Scene.MarkChanged();
            }
            y += 26;
        }

        // ---- post / sky shader graphs
        Header("POST / SKY SHADER GRAPHS");
        var postGraphs = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Shader && e.Extension == ".shadergraph").OrderBy(e => e.Name)
            .Where(e => AssetDatabase.LoadShaderGraph(e.Guid)?.ShaderType == ShaderTypes.Post).ToList();
        var skyGraphs = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Shader && e.Extension == ".shadergraph").OrderBy(e => e.Name)
            .Where(e => AssetDatabase.LoadShaderGraph(e.Guid)?.ShaderType == ShaderTypes.Sky).ToList();
        {
            var names = new List<string> { "None" }; names.AddRange(postGraphs.Select(l => l.Name));
            int cur = 0;
            for (int i = 0; i < postGraphs.Count; i++) if (postGraphs[i].Guid == app.Scene.Lighting.PostGraphGuid) cur = i + 1;
            Gui.LabelClipped(new Rect(body.x + pad, y, 86, 20), "Post Graph", Theme.Text, TextAlign.Left, 11);
            int ni = Gui.Dropdown(new Rect(body.x + pad + 90, y, 180, 20), names.ToArray(), cur, 0, "dbg/postgraph");
            if (ni != cur) { app.Scene.Lighting.PostGraphGuid = ni <= 0 ? "" : postGraphs[ni - 1].Guid; app.Scene.MarkChanged(); }
            y += 26;
        }
        {
            var names = new List<string> { "None" }; names.AddRange(skyGraphs.Select(l => l.Name));
            int cur = 0;
            for (int i = 0; i < skyGraphs.Count; i++) if (skyGraphs[i].Guid == app.Scene.Lighting.SkyGraphGuid) cur = i + 1;
            Gui.LabelClipped(new Rect(body.x + pad, y, 86, 20), "Sky Graph", Theme.Text, TextAlign.Left, 11);
            int ni = Gui.Dropdown(new Rect(body.x + pad + 90, y, 180, 20), names.ToArray(), cur, 0, "dbg/skygraph");
            if (ni != cur) { app.Scene.Lighting.SkyGraphGuid = ni <= 0 ? "" : skyGraphs[ni - 1].Guid; app.Scene.MarkChanged(); }
            y += 26;
        }
        Gui.EndScroll("dbg-panel", body);
    }
}
