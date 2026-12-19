using Orion.Assets;
using Orion.Rendering;
using Orion.UI;

namespace Orion.Editor;

/// <summary>Editor chrome & panels (menu bar, toolbar, hierarchy, scene view, status bar).</summary>
public static partial class Panels
{
    static UIDrawList D => Gui.Draw;
    static UIInput In => Gui.In;

    public static void DrawAll(EditorApp app, int w, int h)
    {
        // The Editor Style window floats above everything: block input to panels underneath it, then draw it on top.
        Rect styleRect = default;
        if (app.StyleWindowOpen)
        {
            styleRect = StyleWindowRectFor(app, w, h);
            app.StyleWindowRect = styleRect;
            Gui.PushBlocker(styleRect);
        }
        else { _styleDrawn = false; _styleParts.Clear(); }
        DrawMenuBar(app, app._rectMenu);
        DrawToolbar(app, app._rectToolbar);
        app.Dock.Draw(app, app._rectDock);
        DrawStatusBar(app, app._rectStatus, w, h);
        if (app.StyleWindowOpen)
        {
            Gui.PopBlocker();
            DrawStyleWindow(app, styleRect);
        }
    }

    /// <summary>Content rect (without the panel's own 24px mini toolbar) for the Scene / Game panels.</summary>
    public static Rect SceneViewportFromPanel(Rect panelRect)
        => new Rect(panelRect.x + 1, panelRect.y + 25, Math.Max(8f, panelRect.width - 2), Math.Max(8f, panelRect.height - 26));

    /// <summary>Draws a single dockable panel (called by DockManager for the active tab of a stack or float).</summary>
    public static void DrawPanel(EditorApp app, string id, Rect r)
    {
        if (r.width < 4 || r.height < 4) return;
        switch (id)
        {
            case "hierarchy": DrawHierarchy(app, r); break;
            case "inspector": DrawInspector(app, r); break;
            case "project": DrawProjectPanelRoot(app, r); break;
            case "console": DrawConsolePanelRoot(app, r); break;
            case "animation": DrawAnimationPanel(app, r); break;
            case "scene": DrawScenePanel(app, r); break;
            case "game": DrawGamePanel(app, r); break;
            case "shadergraph": DrawShaderGraphPanel(app, r); break;
            case "animator": DrawAnimatorPanel(app, r); break;
            case "debugger": DrawDebuggerPanel(app, r); break;
        }
    }

    // ================================================================== shared chrome helpers
    public static void PanelFrame(Rect r, Color bg)
    {
        D.Rect(r, bg);
        D.Border(r, Theme.Border, 0f, 1f);
    }

    public static void TabBar(Rect r)
    {
        D.Rect(r, Theme.BgTabBar);
        D.Rect(new Rect(r.x, r.yMax - 1, r.width, 1), Theme.Border);
    }

    public static void Tab(Rect r, string title, bool active, int badge = -1, Color? activeColor = null)
    {
        bool hover = Gui.Hover(r);
        if (active)
        {
            D.Rect(r, Theme.BgTabActive);
            D.Rect(new Rect(r.x, r.y, r.width, 2), activeColor ?? Theme.Accent); // subtle top accent strip
            D.Rect(new Rect(r.x, r.yMax - 1, r.width, 1), Theme.BgTabActive);   // connect to panel body
        }
        else if (hover) D.Rect(r, Theme.BgTabHover);
        var tc = active ? Theme.TextBright : (hover ? Theme.Text : Theme.TextDim);
        float tw = Gui.TextWidth(title);
        float bx = r.x + 12;
        if (badge >= 0)
        {
            float bw = Math.Max(20, badge.ToString().Length * 7 + 9);
            D.Rect(new Rect(r.x + 8, r.center.y - 8, bw, 15), new Color(0, 0, 0, 0.35f), 3f);
            Gui.Label(new Rect(r.x + 8, r.y, bw, r.height), badge.ToString(), active ? Theme.TextBright : Theme.TextDim, TextAlign.Center, 10);
            bx = r.x + 10 + bw + 5;
        }
        Gui.Label(new Rect(bx, r.y, r.width - (bx - r.x), r.height), title, tc);
    }

    static bool MiniButton(Rect r, string text, bool selected = false, bool arrow = false)
    {
        bool hover = Gui.Hover(r);
        if (selected) D.Rect(r, Gui.ColSelection, 2f);
        else if (hover) D.Rect(r, new Color(1, 1, 1, 0.08f), 2f);
        Color tc = selected ? Theme.TextBright : (hover ? Theme.TextBright : Theme.Text);
        if (arrow)
        {
            Gui.Label(new Rect(r.x, r.y, r.width - 11, r.height), text, tc, TextAlign.Center, 11);
            float ax = r.xMax - 11, ay = r.center.y - 1.5f;
            D.Triangle(new Vector2(ax - 3.6f, ay - 1.5f), new Vector2(ax + 3.6f, ay - 1.5f), new Vector2(ax, ay + 3f), selected ? Theme.TextBright : Theme.TextDim);
        }
        else Gui.Label(r, text, tc, TextAlign.Center, 11);
        if (hover && In.LeftPressed) { Gui.Pressed(r); return true; }
        return false;
    }

    // ================================================================== menu bar
    static readonly string[] MenuNames = { "File", "Edit", "Assets", "GameObject", "Component", "Window", "Help" };

    static void DrawMenuBar(EditorApp app, Rect r)
    {
        D.Rect(r, Theme.BgMenu);
        D.Rect(new Rect(r.x, r.yMax - 1, r.width, 1), Theme.Border);
        float x = 6;
        foreach (var name in MenuNames)
        {
            float w = Gui.TextWidth(name) + 18;
            var item = new Rect(x, r.y + 1, w, r.height - 2);
            bool hover = Gui.Hover(item);
            if (hover) D.Rect(item, Theme.Selection, 2f);
            Gui.Label(item, name, hover ? Theme.SelectionText : Theme.Text, TextAlign.Center);
            if (hover && In.LeftPressed)
            {
                Gui.Pressed(item);
                string menu = name;
                Gui.OpenPopup("menu:" + menu, new Rect(item.x, r.yMax, 1, 10), 236, pr => DrawMenuPopup(app, menu, pr));
            }
            x += w;
        }
        // right side project label
        Gui.Label(new Rect(r.xMax - 320, r.y, 314, r.height), "Orion Engine  —  Sample Project", Theme.TextDim, TextAlign.Right, 11);
    }

    static void DrawMenuPopup(EditorApp app, string menu, Rect pr)
    {
        var items = BuildMenuItems(app, menu);
        float h = 8;
        foreach (var it in items) h += it.sep ? 7 : 23;
        var bg = new Rect(pr.x, pr.y, pr.width, h);
        D.Shadow(bg, 3, 6, new Color(0, 0, 0, 0.4f));
        D.Rect(bg, Color.Hex(0x383838));
        D.Border(bg, Theme.Border, 3f, 1f);
        float y = bg.y + 4;
        foreach (var it in items)
        {
            if (it.sep) { D.Rect(new Rect(bg.x + 8, y + 3, bg.width - 16, 1), Color.Hex(0x4A4A4A)); y += 7; continue; }
            var row = new Rect(bg.x + 2, y, bg.width - 4, 22);
            bool hover = it.enabled && Gui.Hover(row);
            if (hover) D.Rect(row, Theme.Selection, 2f);
            Gui.LabelClipped(new Rect(row.x + 8, row.y, row.width - 72, row.height), it.label, it.enabled ? (hover ? Theme.SelectionText : Theme.Text) : Theme.TextDisabled, TextAlign.Left, 12);
            if (!string.IsNullOrEmpty(it.shortcut)) Gui.Label(new Rect(row.xMax - 66, row.y, 58, row.height), it.shortcut, it.enabled ? Theme.TextDim : Theme.TextDisabled, TextAlign.Right, 11);
            if (hover && In.LeftPressed) { Gui.Pressed(row); it.action?.Invoke(); Gui.RequestPopupClose(); }
            y += 23;
        }
    }

    struct MenuItemDef { public string label, shortcut; public Action action; public bool enabled, sep; }
    static MenuItemDef Item(string label, Action action, string shortcut = null, bool enabled = true) => new() { label = label, action = action, shortcut = shortcut, enabled = enabled };
    static MenuItemDef Sep() => new() { sep = true };

    static List<MenuItemDef> BuildMenuItems(EditorApp app, string menu)
    {
        var list = new List<MenuItemDef>();
        switch (menu)
        {
            case "File":
                list.Add(Item("New Scene", () => { app.LoadScene("Assets/Scenes/Untitled.scene"); }));
                list.Add(Item("Open Sample Scene", () => app.LoadScene(app.DefaultSceneRel)));
                list.Add(Item("Save Scene", () => app.SaveScene(), "Ctrl+S"));
                list.Add(Sep());
                list.Add(Item("Take Screenshot", () => { Directory.CreateDirectory(Path.Combine(app.ProjectRoot, "Screenshots")); ScreenCapture.SaveWindowPng(app.Hwnd, Path.Combine(app.ProjectRoot, "Screenshots", "Screenshot.png")); Debug.Log("Screenshot saved to Screenshots/Screenshot.png"); }));
                list.Add(Sep());
                list.Add(Item("Exit", () => app.Quit()));
                break;
            case "Edit":
                list.Add(Item(app.Undo.CanUndo ? "Undo " + app.UndoLabelText : "Undo", () => app.UndoAction(), "Ctrl+Z", app.Undo.CanUndo && !app.Playing));
                list.Add(Item(app.Undo.CanRedo ? "Redo " + app.RedoLabelText : "Redo", () => app.RedoAction(), "Ctrl+Y", app.Undo.CanRedo && !app.Playing));
                list.Add(Sep());
                list.Add(Item("Copy", () => app.CopySelected(), "Ctrl+C", app.SelectedObject != null));
                list.Add(Item("Paste", () => app.PasteIntoSelection(), "Ctrl+V", app.HasClipboard));
                list.Add(Item("Duplicate", () => app.DuplicateSelected(), "Ctrl+D", app.SelectedObject != null));
                list.Add(Item("Delete", () => app.DeleteSelected(), "Del", app.SelectedObject != null));
                list.Add(Sep());
                list.Add(Item("Preferences…", () => app.OpenEditorStyle(), "Ctrl+,"));
                break;
            case "Assets":
                list.Add(Item("Refresh", () => app.RefreshAssets(), "F5"));
                list.Add(Sep());
                list.Add(Item("Create Material", () => app.CreateNewMaterial()));
                list.Add(Item("Create Shader Graph", () => app.CreateNewShaderGraph()));
                list.Add(Item("Create Animation Clip", () => app.CreateNewAnimation()));
                list.Add(Item("Create Animator Controller", () => app.CreateNewAnimatorController()));
                list.Add(Item("Create Folder", () => app.CreateFolder(app.ProjectFolder + "/New Folder")));
                break;
            case "GameObject":
                list.Add(Item("Create Empty", () => { app.SetUndoLabel("Create GameObject"); var go = app.Scene.CreateGameObject("GameObject"); app.Select(go); }));
                list.Add(Sep());
                list.Add(Item("3D Object/Cube", () => app.CreatePrimitive("Cube", "Red Paint", "Cube")));
                list.Add(Item("3D Object/Sphere", () => app.CreatePrimitive("Sphere", "Gold", "Sphere")));
                list.Add(Item("3D Object/Plane", () => app.CreatePrimitive("Plane", "Ground Tiles", "Plane")));
                list.Add(Item("3D Object/Torus", () => app.CreatePrimitive("Torus", "Chrome", "Torus")));
                list.Add(Item("3D Object/Cylinder", () => app.CreatePrimitive("Cylinder", "Metal Panels", "Cylinder")));
                list.Add(Sep());
                list.Add(Item("Light/Directional Light", () => app.CreateLight(LightType.Directional)));
                list.Add(Item("Light/Point Light", () => app.CreateLight(LightType.Point)));
                list.Add(Item("Light/Spot Light", () => app.CreateLight(LightType.Spot)));
                list.Add(Item("Camera", () => app.CreateCamera()));
                break;
            case "Component":
                list.Add(Item("Mesh Renderer", () => app.AddComponentToSelected<MeshRenderer>()));
                list.Add(Item("Light", () => app.AddComponentToSelected<Light>()));
                list.Add(Item("Camera", () => app.AddComponentToSelected<Camera>()));
                list.Add(Item("Rigidbody", () => app.AddComponentToSelected<Rigidbody>()));
                list.Add(Item("Box Collider", () => app.AddComponentToSelected<BoxCollider>()));
                list.Add(Item("Sphere Collider", () => app.AddComponentToSelected<SphereCollider>()));
                list.Add(Item("Animator", () => app.AddComponentToSelected<Animator>()));
                break;
            case "Window":
                foreach (var pd in DockManager.PanelDefs)
                {
                    string id = pd.id;
                    bool open = app.Dock.ContainsPanel(id);
                    list.Add(Item((open ? "[x] " : "[   ] ") + pd.title, () => { if (app.Dock.ContainsPanel(id)) app.Dock.ClosePanel(id); else app.Dock.OpenPanel(id); }));
                }
                list.Add(Sep());
                list.Add(Item("Reset Layout", () => app.ResetLayout()));
                list.Add(Item("Console/Clear", () => Debug.Clear()));
                list.Add(Item("Animation/Edit Selected Clip", () => app.OpenAnimationPanelFor(app.SelectedObject)));
                break;
            case "Help":
                list.Add(Item("About Orion Engine", () => Debug.Log("Orion Engine 0.1 — C# 3D engine on WebGPU (wgpu-native via Silk.NET), BEPUphysics v2, custom UI & RenderGraph.")));
                break;
        }
        return list;
    }

    // ================================================================== toolbar
    static void DrawToolbar(EditorApp app, Rect r)
    {
        D.Rect(r, Theme.BgToolbar);
        D.Rect(new Rect(r.x, r.yMax - 1, r.width, 1), Theme.Border);
        float ty = r.y + 5, th = r.height - 10;

        // left: tool buttons
        float x = 8;
        for (int i = 0; i < 4; i++)
        {
            var br = new Rect(x, ty, 34, th);
            bool hover = Gui.Hover(br);
            if (app.Tool == i) D.Rect(br, Theme.Selection, 3f);
            else if (hover) D.Rect(br, new Color(1, 1, 1, 0.09f), 3f);
            var ir = new Rect(br.x + 8, br.y + (br.height - 18) / 2f, 18, 18);
            DrawToolIcon(i, ir, app.Tool == i ? Color.white : Theme.Text);
            if (hover && In.LeftPressed) { Gui.Pressed(br); app.Tool = i; }
            x += 36;
        }

        // pivot / local toggles
        x += 6;
        D.Rect(new Rect(x - 4, ty + 4, 1, th - 8), Color.Hex(0x262626));
        if (MiniButton(new Rect(x, ty + 7, 50, th - 14), app.PivotCenter ? "Center" : "Pivot")) app.PivotCenter = !app.PivotCenter;
        if (MiniButton(new Rect(x + 54, ty + 7, 44, th - 14), app.LocalSpace ? "Local" : "Global")) app.LocalSpace = !app.LocalSpace;

        // center playback controls
        float cx = r.center.x - 54;
        var playR = new Rect(cx, ty + 3, 36, th - 6);
        var pauseR = new Rect(cx + 38, ty + 3, 36, th - 6);
        var stepR = new Rect(cx + 76, ty + 3, 36, th - 6);
        bool playHover = Gui.Hover(playR);
        if (app.Playing && !app.Paused) D.Rect(playR, Color.Hex(0x2E6DB4), 3f);
        else if (playHover) D.Rect(playR, new Color(1, 1, 1, 0.09f), 3f);
        Icons.Play(new Rect(playR.x + 9, playR.y + 5, 18, 18), app.Playing && !app.Paused ? Color.white : Color.Hex(0xBFBFBF));
        if (playHover && In.LeftPressed) { Gui.Pressed(playR); app.TogglePlay(); }

        bool pauseHover = Gui.Hover(pauseR);
        if (app.Playing && app.Paused) D.Rect(pauseR, Color.Hex(0x2E6DB4), 3f);
        else if (pauseHover) D.Rect(pauseR, new Color(1, 1, 1, 0.09f), 3f);
        Icons.Pause(new Rect(pauseR.x + 9, pauseR.y + 5, 18, 18), app.Playing && app.Paused ? Color.white : (app.Playing ? Color.Hex(0xDADADA) : Color.Hex(0x8A8A8A)));
        if (pauseHover && In.LeftPressed) { Gui.Pressed(pauseR); app.TogglePause(); }

        bool stepHover = Gui.Hover(stepR);
        if (stepHover) D.Rect(stepR, new Color(1, 1, 1, 0.09f), 3f);
        Icons.Step(new Rect(stepR.x + 9, stepR.y + 5, 18, 18), app.Playing ? Theme.Text : Color.Hex(0x8A8A8A));
        if (stepHover && In.LeftPressed) { Gui.Pressed(stepR); app.StepPlay(); }

        // right: Editor Style (Preferences) gear + Layers dropdown (scene visibility). Layout toggling lives in the Window menu and Play/Pause/Step live in the centre.
        {
            var gearR = new Rect(r.xMax - 108, ty + 7, 28, th - 14);
            _toolbarSettingsRect = gearR;
            bool gearHover = Gui.Hover(gearR);
            if (app.StyleWindowOpen) D.Rect(gearR, Theme.Selection, 3f);
            else if (gearHover) D.Rect(gearR, new Color(1, 1, 1, 0.09f), 3f);
            Icons.Gear(new Rect(gearR.x + 6, gearR.y + (gearR.height - 16) / 2f, 16, 16), app.StyleWindowOpen || gearHover ? Color.white : Theme.Text);
            if (gearHover && In.LeftPressed) { Gui.Pressed(gearR); app.ToggleEditorStyle(); }
        }
        DrawLayersMenu(app, new Rect(r.xMax - 74, ty + 7, 66, th - 14));
    }

    static Rect _toolbarSettingsRect;
    /// <summary>Screen rect of the toolbar Editor Style (gear) button as drawn on the last frame (for automated tests).</summary>
    public static bool TryGetToolbarSettingsButtonRect(out Rect rect) { rect = _toolbarSettingsRect; return _toolbarSettingsRect.width > 0; }

    static readonly Dictionary<string, Rect> _layersMenuItems = new();
    static Rect _layersButtonRect;
    /// <summary>Screen rect of the toolbar Layers button as drawn on the last frame (for automated tests).</summary>
    public static bool TryGetLayersButtonRect(out Rect rect) { rect = _layersButtonRect; return _layersButtonRect.width > 0; }
    /// <summary>Screen rect of an entry of the open Layers menu: "layer:&lt;i&gt;" or "showall" (for automated tests).</summary>
    public static bool TryGetLayersMenuItemRect(string key, out Rect rect)
    {
        rect = default;
        return key != null && _layersMenuItems.TryGetValue(key, out rect);
    }

    static void DrawEyeGlyph(Rect r, bool visible, Color c)
    {
        var ctr = r.center;
        if (visible)
        {
            D.Ring(ctr, 5.2f, c, 1.3f);
            D.Circle(ctr, 2.0f, c);
        }
        else
        {
            D.Ring(ctr, 5.0f, new Color(c.r, c.g, c.b, c.a * 0.65f), 1.2f);
            D.Line(new Vector2(r.x + 2f, r.yMax - 2f), new Vector2(r.xMax - 2f, r.y + 2f), 1.6f, c);
        }
    }

    static void DrawLayersMenu(EditorApp app, Rect br)
    {
        _layersButtonRect = br;
        bool hover = Gui.Hover(br);
        bool anyHidden = app.HiddenLayers.Count > 0;
        if (hover) D.Rect(br, new Color(1, 1, 1, 0.09f), 2f);
        Color tc = anyHidden ? Theme.Yellow : (hover ? Theme.TextBright : Theme.Text);
        Gui.Label(new Rect(br.x, br.y, br.width - 12, br.height), "Layers", tc, TextAlign.Center, 11);
        float ax = br.xMax - 11, ay = br.center.y - 1.5f;
        D.Triangle(new Vector2(ax - 3.6f, ay - 1.5f), new Vector2(ax + 3.6f, ay - 1.5f), new Vector2(ax, ay + 3f), anyHidden ? Theme.Yellow : Theme.TextDim);
        if (hover && In.LeftPressed)
        {
            Gui.Pressed(br);
            const float rowH = 22f, headerH = 20f, pad = 5f, sep = 6f, width = 196f;
            float h = pad + headerH + app.LayerNames.Count * rowH + sep + rowH + pad;
            _layersMenuItems.Clear();
            Gui.OpenPopup("layers-menu", new Rect(br.xMax - width, br.yMax + 1, 1, 0), width, pr =>
            {
                var bg = new Rect(pr.x, pr.y, pr.width, h);
                D.Shadow(bg, 4, 8, new Color(0, 0, 0, 0.45f));
                D.Rect(bg, Color.Hex(0x383838), 4f);
                D.Border(bg, Theme.Border, 4f, 1f);
                float y = bg.y + pad;
                Gui.Label(new Rect(bg.x + 10, y, bg.width - 20, headerH), "Scene Visibility", Theme.TextDim, TextAlign.Left, 11);
                y += headerH;
                for (int i = 0; i < app.LayerNames.Count; i++)
                {
                    int layer = i;
                    var row = new Rect(bg.x + 3, y, bg.width - 6, rowH - 1);
                    _layersMenuItems["layer:" + i] = row;
                    bool rh = Gui.Hover(row);
                    bool visible = !app.HiddenLayers.Contains(layer);
                    if (rh) D.Rect(row, Theme.Selection, 3f);
                    DrawEyeGlyph(new Rect(row.x + 8, row.y + 4, 14, 14), visible, rh ? Theme.SelectionText : (visible ? Theme.Text : Theme.TextDisabled));
                    Gui.LabelClipped(new Rect(row.x + 28, row.y, row.width - 34, row.height), app.LayerNames[i], rh ? Theme.SelectionText : (visible ? Theme.Text : Theme.TextDisabled), TextAlign.Left, 12);
                    if (rh && In.LeftPressed) { Gui.ConsumeClick(); app.ToggleLayerVisibility(layer); }
                    y += rowH;
                }
                D.Rect(new Rect(bg.x + 8, y + 2, bg.width - 16, 1), Color.Hex(0x4A4A4A));
                y += sep;
                {
                    bool hiddenNow = app.HiddenLayers.Count > 0;
                    var row = new Rect(bg.x + 3, y, bg.width - 6, rowH - 1);
                    _layersMenuItems["showall"] = row;
                    bool rh = Gui.Hover(row);
                    if (rh && hiddenNow) D.Rect(row, Theme.Selection, 3f);
                    Gui.Label(new Rect(row.x + 28, row.y, row.width - 34, row.height), "Show All", hiddenNow ? (rh ? Theme.SelectionText : Theme.Text) : Theme.TextDisabled, TextAlign.Left, 12);
                    if (rh && In.LeftPressed && hiddenNow) { Gui.ConsumeClick(); app.ShowAllLayers(); Gui.ClosePopup(); }
                }
            }, h);
        }
    }

    static void DrawToolIcon(int i, Rect r, Color c)
    {
        switch (i)
        {
            case 0: Icons.Move(r, c); break;
            case 1: Icons.Rotate(r, c); break;
            case 2: Icons.Scale(r, c); break;
            default: Icons.Hand(r, c); break;
        }
    }

    // ================================================================== scene / game panels
    static void PanelMiniToolbar(Rect r, out Rect bar)
    {
        bar = new Rect(r.x + 1, r.y + 1, r.width - 2, 24);
        D.Rect(bar, Color.Hex(0x333333));
        D.Rect(new Rect(bar.x, bar.yMax - 1, bar.width, 1), Theme.Border);
    }

    static void DrawScenePanel(EditorApp app, Rect r)
    {
        PanelFrame(r, Theme.BgPanelDark);
        PanelMiniToolbar(r, out var sub);
        float x = sub.x + 6;
        if (MiniButton(new Rect(x, sub.y + 3, 62, 18), "Shaded", false, true)) { }
        x += 66;
        if (MiniButton(new Rect(x, sub.y + 3, 34, 18), "2D")) { }
        x += 40;
        D.Rect(new Rect(x, sub.y + 5, 1, 14), Color.Hex(0x4A4A4A));
        x += 8;
        if (MiniButton(new Rect(x, sub.y + 3, 42, 18), "Grid", app.SceneGrid)) app.SceneGrid = !app.SceneGrid;
        x += 44;
        if (MiniButton(new Rect(x, sub.y + 3, 58, 18), "Shadows", app.SceneShadows)) app.SceneShadows = !app.SceneShadows;
        x += 60;
        if (MiniButton(new Rect(x, sub.y + 3, 44, 18), "SSAO", app.SceneSsao)) app.SceneSsao = !app.SceneSsao;
        x += 46;
        if (MiniButton(new Rect(x, sub.y + 3, 48, 18), "Bloom", app.SceneBloom)) app.SceneBloom = !app.SceneBloom;
        x += 50;
        if (sub.width > 380 && MiniButton(new Rect(x, sub.y + 3, 56, 18), "Gizmos", app.SceneGizmos)) app.SceneGizmos = !app.SceneGizmos;
        Gui.Label(new Rect(sub.xMax - 120, sub.y, 114, 24), "Perspective", Theme.TextDim, TextAlign.Right, 11);

        var vp = app.SceneViewport;
        if (vp.width < 4 || vp.height < 4) return;
        D.Rect(vp, new Color(0.07f, 0.08f, 0.1f, 1f));
        if (app.SceneResult?.Final != null && app.SceneTextureId >= 0)
            D.Image(vp, app.SceneTextureId, Color.white);
        DrawSceneOverlay(app, vp);
    }

    static void DrawGamePanel(EditorApp app, Rect r)
    {
        PanelFrame(r, Theme.BgPanelDark);
        PanelMiniToolbar(r, out var sub);
        float x = sub.x + 6;
        if (MiniButton(new Rect(x, sub.y + 3, 84, 18), "Display 1", false, true)) { }
        x += 88;
        if (MiniButton(new Rect(x, sub.y + 3, 94, 18), "Free Aspect", false, true)) { }
        x += 98;
        if (MiniButton(new Rect(x, sub.y + 3, 38, 18), "1x", false, true)) { }
        if (sub.width > 330 && MiniButton(new Rect(x + 42, sub.y + 3, 44, 18), "Stats", false)) { }
        Gui.Label(new Rect(sub.xMax - 110, sub.y, 104, 24), app.Playing ? (app.Paused ? "Paused" : "Playing") : "Edit Mode", app.Playing ? Theme.Green : Theme.TextDim, TextAlign.Right, 11);

        var vp = app.GameViewport;
        if (vp.width < 4 || vp.height < 4) return;
        D.Rect(vp, new Color(0.07f, 0.08f, 0.1f, 1f));
        if (app.GameResult?.Final != null && app.GameTextureId >= 0)
            D.Image(vp, app.GameTextureId, Color.white);
        if (!app.Playing)
        {
            var hint = new Rect(vp.x + 8, vp.y + 8, 186, 22);
            D.Rect(hint, new Color(0, 0, 0, 0.55f), 3f);
            Gui.Label(hint, "Game view  —  press Play to run", Theme.Text, TextAlign.Center, 11);
        }
        else if (app.Paused)
        {
            var hint = new Rect(vp.x + 8, vp.y + 8, 84, 22);
            D.Rect(hint, new Color(0.18f, 0.43f, 0.7f, 0.85f), 3f);
            Gui.Label(hint, "Paused", Color.white, TextAlign.Center, 11);
        }
    }

    static void DrawSceneOverlay(EditorApp app, Rect vp)
    {
        // (object selection highlight is now rendered as a silhouette outline inside the scene render graph)
        // component gizmos (camera frustums, light ranges, collider wireframes + icons) sit underneath the transform gizmo;
        // their handles take hover/drag priority when the mouse is directly on a handle, and are drawn after the gizmo.
        ComponentGizmos.DrawVisuals(app, vp);
        ComponentGizmos.PreInteract(app, vp);
        GizmoController.DrawAndInteract(app, vp);
        ComponentGizmos.DrawHandles(app, vp);

        // axis gizmo (top right) — clipped to the scene viewport so it can never paint over neighbouring panels
        Gui.PushClip(vp);
        {
            Vector2 gc = new(vp.xMax - 40, vp.y + 40);
            var rot = Quaternion.Euler(app.CamPitch, app.CamYaw, 0);
            var inv = rot.Inverse();
            (Vector3 axis, Color col, string label)[] axes =
            {
                (Vector3.right, Color.Hex(0xE0605A), "X"),
                (Vector3.up, Color.Hex(0x7BD37B), "Y"),
                (Vector3.forward, Color.Hex(0x5B9BD5), "Z"),
            };
            D.Circle(gc, 30, new Color(0, 0, 0, 0.28f));
            // sort by depth (z in camera space) so front axis draws last
            var ordered = axes.Select(a => (a, v: inv * a.axis)).OrderBy(t => (inv * t.a.axis).z).ToList();
            foreach (var (a, v) in ordered)
            {
                float rx = v.x, ry = -v.y;
                Vector2 tip = gc + new Vector2(rx, ry) * 22f;
                D.Line(gc, tip, 1.8f, a.col * 0.9f);
                D.Circle(tip, 8.5f, a.col);
                Gui.Label(new Rect(tip.x - 8.5f, tip.y - 8.5f, 17, 17), a.label, new Color(0.08f, 0.08f, 0.08f, 1f), TextAlign.Center, 10);
            }
        }
        Gui.PopClip();

        // viewport interaction — Unity-style scene navigation:
        //   RMB drag: look in place (+ WASD/QE fly, Shift = faster)   Alt+LMB drag: orbit around pivot
        //   MMB drag: pan   Alt+MMB drag: dolly   Wheel: zoom   Hand tool + LMB drag: pan   LMB click: pick
        bool overVp = Gui.HoverRaw(vp);
        if (overVp && !Gui.PopupOpen)
        {
            if (In.RightPressed && !In.Alt) app.CamLooking = true;
            if (In.LeftPressed && In.Alt && !Gui.IsEditing && !Gui.InPopup) app.CamOrbitDrag = true;
            if (In.MiddlePressed)
            {
                if (In.Alt) app.CamZoomDrag = true; else app.CamPanDrag = true;
            }
            if (In.LeftPressed && app.Tool == 3 && !In.Alt && !Gui.IsEditing) app.CamHandDrag = true;
            if (!In.RightDown) app.CamLooking = false;
            if (!In.LeftDown) { app.CamOrbitDrag = false; app.CamHandDrag = false; }
            if (!In.MiddleDown) { app.CamPanDrag = false; app.CamZoomDrag = false; }

            if (app.CamLooking) app.SceneCamLook(In.MouseDelta.x, In.MouseDelta.y);
            if (app.CamOrbitDrag) app.SceneCamOrbit(In.MouseDelta.x, In.MouseDelta.y);
            if (app.CamPanDrag) app.SceneCamPan(In.MouseDelta.x, In.MouseDelta.y);
            if (app.CamZoomDrag) app.SceneCamDolly(In.MouseDelta.y);
            if (app.CamHandDrag) app.SceneCamPan(In.MouseDelta.x, In.MouseDelta.y);
            if (In.Wheel != 0) app.SceneCamZoom(In.Wheel);

            if (In.LeftPressed && !In.Alt && app.Tool != 3 && Gui.IsEditing == false && !GizmoController.Hovering && !ComponentGizmos.Hovering)
            {
                // camera / light icons select their GameObject first (they have no mesh to raycast), then regular scene picking
                var hit = ComponentGizmos.PickIcon(vp, In.MousePos) ?? PickObject(app, vp);
                if (hit != null) { if (In.Ctrl) app.ToggleSelection(hit); else app.Select(hit); }
                else if (!In.Ctrl) app.Deselect();
            }
        }
        if (app.TryDrop(vp, out var droppedAsset))
            HandleSceneDrop(app, vp, droppedAsset);
        // frame selected hotkey: F
        // HUD label
        var hud = new Rect(vp.x + 6, vp.yMax - 24, 300, 18);
        Gui.Label(hud, $"Scene view  ·  {app.SceneResult?.PassesExecuted ?? 0} passes  ·  {app.SceneResult?.DrawCalls ?? 0} draws  ·  {app.SceneResult?.VisibleObjects ?? 0} objects", new Color(1, 1, 1, 0.55f), TextAlign.Left, 11, true, true);
    }

    /// <summary>Projects a world position into the Scene viewport (for tests / overlays).</summary>
    public static Vector2 ProjectWorldToScreen(EditorApp app, Vector3 world, out bool visible)
        => ProjectToViewport(app, app.SceneViewport, world, out visible);

    static Vector2 ProjectToViewport(EditorApp app, Rect vp, Vector3 world, out bool visible)
    {
        var cam = app.SceneCam;
        Matrix4x4 vpM = cam.GetViewProjection(vp.width / MathF.Max(1f, vp.height));
        Vector4 clip = vpM.MultiplyPoint4(world, 1f);
        visible = clip.w > 0.001f;
        float iw = visible ? 1f / clip.w : 0f;
        float nx = clip.x * iw, ny = clip.y * iw;
        return new Vector2(vp.x + (nx * 0.5f + 0.5f) * vp.width, vp.y + (0.5f - ny * 0.5f) * vp.height);
    }

    static GameObject PickObject(EditorApp app, Rect vp)
    {
        var cam = app.SceneCam;
        Matrix4x4 vpM = cam.GetViewProjection(vp.width / MathF.Max(1f, vp.height));
        Matrix4x4 inv = vpM.Inverse();
        float nx = ((In.MousePos.x - vp.x) / vp.width) * 2f - 1f, ny = 1f - ((In.MousePos.y - vp.y) / vp.height) * 2f;
        Vector3 nearP = inv.MultiplyPoint(new Vector3(nx, ny, 0f));
        Vector3 farP = inv.MultiplyPoint(new Vector3(nx, ny, 1f));
        Vector3 origin = cam.Position, dir = (farP - nearP).normalized;
        GameObject best = null; float bestT = float.MaxValue;
        foreach (var mr in app.Scene.FindComponents<MeshRenderer>())
        {
            if (!mr.Enabled || !mr.GameObject.ActiveInHierarchy) continue;
            if (app.IsLayerHidden(mr.GameObject.Layer)) continue;
            var mf = mr.GameObject.GetComponent<MeshFilter>();
            if (mf == null || !mf.Enabled) continue;
            var mesh = AssetDatabase.LoadMesh(mf.MeshGuid);
            if (mesh == null) continue;
            // exact ray vs oriented bounding box in the object's local space (ray parameter t is preserved by affine transforms)
            Matrix4x4 toLocal = mr.Transform.WorldToLocalMatrix;
            Vector3 lo = toLocal.MultiplyPoint3x4(origin);
            Vector3 ld = toLocal.MultiplyVector(dir);
            Vector3 bmin = mesh.Bounds.min, bmax = mesh.Bounds.max;
            float tmin = 0f, tmax = float.MaxValue;
            bool hit = true;
            for (int a = 0; a < 3 && hit; a++)
            {
                float o = lo[a], d = ld[a], mn = bmin[a], mx = bmax[a];
                if (MathF.Abs(d) < 1e-8f)
                {
                    if (o < mn || o > mx) hit = false;
                }
                else
                {
                    float t1 = (mn - o) / d, t2 = (mx - o) / d;
                    if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
                    if (t1 > tmin) tmin = t1;
                    if (t2 < tmax) tmax = t2;
                    if (tmin > tmax) hit = false;
                }
            }
            if (!hit || tmin <= 0.01f) continue;
            if (tmin < bestT) { bestT = tmin; best = mr.GameObject; }
        }
        // imported skinned models: ray vs the oriented bounds of the model's bind-pose mesh
        foreach (var smr in app.Scene.FindComponents<SkinnedMeshRenderer>())
        {
            if (!smr.Enabled || !smr.GameObject.ActiveInHierarchy) continue;
            if (app.IsLayerHidden(smr.GameObject.Layer)) continue;
            var model = AssetDatabase.LoadModel(smr.ModelGuid);
            if (model?.Mesh == null) continue;
            Matrix4x4 toLocal = smr.Transform.WorldToLocalMatrix;
            Vector3 lo = toLocal.MultiplyPoint3x4(origin);
            Vector3 ld = toLocal.MultiplyVector(dir);
            Vector3 bmin = model.Mesh.Bounds.min, bmax = model.Mesh.Bounds.max;
            float tmin = 0f, tmax = float.MaxValue;
            bool hit = true;
            for (int a = 0; a < 3 && hit; a++)
            {
                float o = lo[a], d = ld[a], mn = bmin[a], mx = bmax[a];
                if (MathF.Abs(d) < 1e-8f) { if (o < mn || o > mx) hit = false; }
                else
                {
                    float t1 = (mn - o) / d, t2 = (mx - o) / d;
                    if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
                    if (t1 > tmin) tmin = t1;
                    if (t2 < tmax) tmax = t2;
                    if (tmin > tmax) hit = false;
                }
            }
            if (!hit || tmin <= 0.01f) continue;
            if (tmin < bestT) { bestT = tmin; best = smr.GameObject; }
        }
        return best;
    }

    // ================================================================== simple popup menu helper
    static void DrawSimplePopup(Rect pr, (string label, Action action)[] items)
    {
        var bg = new Rect(pr.x, pr.y, pr.width, items.Length * 23 + 8);
        D.Shadow(bg, 3, 6, new Color(0, 0, 0, 0.4f));
        D.Rect(bg, Color.Hex(0x383838));
        D.Border(bg, Theme.Border, 3f, 1f);
        for (int i = 0; i < items.Length; i++)
        {
            var row = new Rect(bg.x + 2, bg.y + 4 + i * 23, bg.width - 4, 22);
            bool hover = Gui.Hover(row);
            if (hover) D.Rect(row, Theme.Selection, 2f);
            Gui.Label(new Rect(row.x + 8, row.y, row.width - 10, row.height), items[i].label, hover ? Theme.SelectionText : Theme.Text);
            if (hover && In.LeftPressed) { Gui.Pressed(row); items[i].action?.Invoke(); Gui.RequestPopupClose(); }
        }
    }

    // ================================================================== status bar
    static void DrawStatusBar(EditorApp app, Rect r, int w, int h)
    {
        D.Rect(r, Color.Hex(0x2C2C2C));
        D.Rect(new Rect(r.x, r.y, r.width, 1), Theme.Border);
        string left = $"Orion Engine 0.2.2  ·  WebGPU: {Gpu.AdapterName} ({Gpu.BackendName})  ·  Scene: {app.Scene?.Name}  ·  {app.Fps:F0} FPS  ·  {Gpu.LiveTextures} tex";
        Gui.Label(new Rect(r.x + 8, r.y, r.width - 320, r.height), left, Theme.TextDim, TextAlign.Left, 11);
        string right = app.Playing ? (app.Paused ? "Play Mode (Paused)" : "Play Mode") : "Edit Mode";
        Gui.Label(new Rect(r.xMax - 300, r.y, 292, r.height), right, app.Playing ? (app.Paused ? Theme.Yellow : Theme.Green) : Theme.TextDim, TextAlign.Right, 11);
    }

    // ================================================================== asset drop & drag ghost
    static void HandleSceneDrop(EditorApp app, Rect vp, AssetEntry asset)
    {
        if (asset == null) return;
        switch (asset.Kind)
        {
            case AssetKind.Material:
                {
                    var hit = PickObject(app, vp);
                    var mr = hit?.GetComponent<MeshRenderer>();
                    if (mr != null) { app.SetUndoLabel("Assign Material"); mr.MaterialGuid = asset.Guid; app.Select(hit); }
                    break;
                }
            case AssetKind.Animation:
                {
                    var hit = PickObject(app, vp);
                    var an = hit?.GetComponent<Animator>();
                    if (an != null) { app.SetUndoLabel("Assign Animation"); an.ClipGuid = asset.Guid; app.Select(hit); app.OpenAnimationPanelFor(hit); }
                    break;
                }
            case AssetKind.Model:
                {
                    Vector3 pos = ScreenToGround(app, vp, In.MousePos, out bool ok);
                    if (!ok) pos = app.CamTargetSet + app.SceneCam.Transform.Forward * 2f;
                    app.DropSpawnModel(asset, pos);
                    break;
                }
        }
    }

    static Vector3 ScreenToGround(EditorApp app, Rect vp, Vector2 mouse, out bool ok)
    {
        var cam = app.SceneCam;
        Matrix4x4 vpM = cam.GetViewProjection(vp.width / MathF.Max(1f, vp.height));
        Matrix4x4 inv = vpM.Inverse();
        float nx = ((mouse.x - vp.x) / vp.width) * 2f - 1f, ny = 1f - ((mouse.y - vp.y) / vp.height) * 2f;
        Vector3 a = inv.MultiplyPoint(new Vector3(nx, ny, 0f));
        Vector3 b = inv.MultiplyPoint(new Vector3(nx, ny, 1f));
        Vector3 dir = (b - a).normalized;
        Vector3 origin = cam.Position;
        ok = false;
        if (MathF.Abs(dir.y) < 1e-4f) return Vector3.zero;
        float t = -origin.y / dir.y;
        if (t < 0) return Vector3.zero;
        ok = true;
        return origin + dir * t;
    }

    public static void DrawDragGhost(EditorApp app)
    {
        if (!app.DragActive || app.DragAsset == null) return;
        var e = app.DragAsset;
        var prevClip = Gui.Draw.Clip;
        Gui.Draw.SetClip(UIDrawList.InfiniteClip);
        Vector2 m = In.MousePos;
        var r = new Rect(m.x + 14, m.y + 10, Math.Max(104, Gui.TextWidth(e.Name, 11) + 42), 24);
        D.Shadow(r, 4, 6, new Color(0, 0, 0, 0.4f));
        Gui.Box(r, Color.Hex(0x3D3D3D), Theme.Border, 5f);
        int tid = app.GetThumbTextureId(e);
        if (e.IsFolder) Icons.Folder(new Rect(r.x + 5, r.y + 4, 16, 16), Color.Hex(0xC7B878));
        else if (tid >= 0) D.Image(new Rect(r.x + 4, r.y + 4, 16, 16), tid, Color.white, 2f);
        else if (e.Kind == AssetKind.Shader) Icons.NodeGraph(new Rect(r.x + 4, r.y + 4, 18, 16), Color.Hex(0xE5A85C));
        else Icons.File(new Rect(r.x + 4, r.y + 4, 16, 16), Color.Hex(0xC0C0C0), Color.Hex(0x707070));
        Gui.LabelClipped(new Rect(r.x + 25, r.y, r.width - 29, r.height), e.Name, Theme.TextBright, TextAlign.Left, 11);
        Gui.Draw.SetClip(prevClip);
    }
}
