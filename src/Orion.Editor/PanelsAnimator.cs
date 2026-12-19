using Orion.Assets;
using Orion.UI;

namespace Orion.Editor;

/// <summary>Animator Controller editor panel: parameter list, state list, state graph (draggable nodes + transition arrows),
/// state/transition property editor with clip & 1D/2D blend tree editing, and an edit-mode preview playback.</summary>
public static partial class Panels
{
    const float AgBoxW = 108f, AgBoxH = 38f;
    static readonly string[] AgMotionNames = { "Clip", "Blend Tree 1D", "Blend Tree 2D" };
    static readonly string[] AgParamTypes = { "Float", "Int", "Bool", "Trigger" };
    static readonly string[] AgCondModes = { "If", "If Not", "Greater", "Less", "Equals", "Not Equal" };
    static readonly string[] AgLayerModes = { "Override", "Additive" };

    static int _agDragState = -1;
    static Vector2 _agDragOffset;
    static bool _agDragMoved;
    static bool _agAny;

    public static void ResetAnimatorSelection() { _agDragState = -1; _agDragMoved = false; _agAny = false; }
    public static void SetAnimatorAnySelection(bool any) => _agAny = any;

    static Rect AgStateRect(Rect canvas, ControllerState s) => new(canvas.x + s.X, canvas.y + s.Y, AgBoxW, AgBoxH);
    static string AgMotionTag(ControllerMotionType t) => t == ControllerMotionType.BlendTree1D ? "Blend 1D" : t == ControllerMotionType.BlendTree2D ? "Blend 2D" : "Clip";

    static string ClipPicker(List<AssetEntry> clips, string currentGuid, Rect r, string id)
    {
        var opts = new string[clips.Count + 1];
        opts[0] = "(None)";
        int sel = 0;
        for (int i = 0; i < clips.Count; i++) { opts[i + 1] = clips[i].Name; if (clips[i].Guid == currentGuid) sel = i + 1; }
        int picked = Gui.Dropdown(r, opts, sel, MathF.Max(170f, r.width), id);
        if (picked != sel) return picked <= 0 ? "" : clips[picked - 1].Guid;
        return currentGuid;
    }

    static string ParamPicker(AnimatorControllerData ctrl, string current, Rect r, string id, bool numericOnly, bool includeNone = true)
    {
        var names = new List<string>();
        foreach (var p in ctrl.Parameters)
            if (!numericOnly || p.Type == ControllerParameterType.Float || p.Type == ControllerParameterType.Int) names.Add(p.Name);
        int extra = includeNone ? 1 : 0;
        var opts = new string[names.Count + extra];
        int off = 0;
        if (includeNone) { opts[0] = "(None)"; off = 1; }
        int sel = 0;
        for (int i = 0; i < names.Count; i++) { opts[i + off] = names[i]; if (names[i] == current) sel = i + off; }
        if (opts.Length == 0) return current;
        int picked = Gui.Dropdown(r, opts, sel, MathF.Max(140f, r.width), id);
        if (picked == sel) return current;
        if (includeNone && picked == 0) return "";
        int ni = picked - off;
        return ni >= 0 && ni < names.Count ? names[ni] : current;
    }

    public static void DrawAnimatorPanel(EditorApp app, Rect r)
    {
        PanelFrame(r, Theme.BgPanel);
        if (_agDragState >= 0 && !In.LeftDown)
        {
            if (_agDragMoved && app.ControllerData != null) app.SaveControllerLayout();
            _agDragState = -1; _agDragMoved = false;
        }

        // ---- toolbar
        var tool = new Rect(r.x + 1, r.y + 1, r.width - 2, 24);
        D.Rect(tool, Color.Hex(0x333333));
        D.Rect(new Rect(tool.x, tool.yMax - 1, tool.width, 1), Theme.Border);
        var controllers = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Controller).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        float tx = tool.x + 4;
        int cur = controllers.FindIndex(c => c.Guid == app.ControllerGuid);
        string[] opts = controllers.Count == 0 ? new[] { "No Controllers" } : (cur < 0 ? new[] { "Select Controller..." }.Concat(controllers.Select(c => c.Name)).ToArray() : controllers.Select(c => c.Name).ToArray());
        int picked = Gui.Dropdown(new Rect(tx, tool.y + 2, 122, 20), opts, cur < 0 ? 0 : cur, 150, "animctrl/asset");
        if (controllers.Count > 0)
        {
            int newIdx = cur < 0 ? picked - 1 : picked;
            if (newIdx >= 0 && newIdx < controllers.Count && newIdx != cur) app.OpenAnimatorController(controllers[newIdx], app.ControllerPreviewTarget ?? app.SelectedObject);
        }
        tx += 126;
        if (Gui.Button(new Rect(tx, tool.y + 2, 34, 20), "New", false, ButtonStyle.Normal, "animctrl/new")) app.CreateNewAnimatorController();
        tx += 38;
        if (app.ControllerData != null)
        {
            var playB = new Rect(tx, tool.y + 2, 24, 20);
            bool ph = Gui.Hover(playB);
            if (app.ControllerPreviewPlaying) D.Rect(playB, Color.Hex(0x2E6DB4), 2f);
            else if (ph) D.Rect(playB, new Color(1, 1, 1, 0.1f), 2f);
            if (app.ControllerPreviewPlaying) Icons.Pause(new Rect(playB.x + 4, playB.y + 2, 16, 16), Color.white);
            else Icons.Play(new Rect(playB.x + 4, playB.y + 2, 16, 16), app.ControllerPreviewActive ? Theme.Text : Theme.TextDisabled);
            if (ph && In.LeftPressed) { Gui.Pressed(playB); app.ControllerPreviewPlaying = !app.ControllerPreviewPlaying; }
            tx += 28;
            if (app.ControllerPreviewTarget != null)
            {
                string tn = "Target: " + app.ControllerPreviewTarget.Name;
                int remain = (int)(tool.xMax - tx - 6);
                if (app.SelectedObject != null && app.SelectedObject != app.ControllerPreviewTarget && remain > 160)
                {
                    Gui.LabelClipped(new Rect(tx, tool.y, MathF.Max(20, remain - 68), 24), tn, Theme.TextDim, TextAlign.Left, 10);
                    if (Gui.Button(new Rect(tool.xMax - 66, tool.y + 2, 62, 20), "Use Sel.", false, ButtonStyle.Normal, "animctrl/use-sel")) app.SetControllerPreviewTarget(app.SelectedObject);
                }
                else Gui.LabelClipped(new Rect(tx, tool.y, MathF.Max(20, remain), 24), tn, Theme.TextDim, TextAlign.Left, 10);
            }
            else
            {
                Gui.LabelClipped(new Rect(tx, tool.y, MathF.Max(20, tool.xMax - tx - 6), 24), "No skeleton target in scene", Theme.TextDim, TextAlign.Left, 10);
            }
        }

        var body = new Rect(r.x + 1, tool.yMax + 1, r.width - 2, r.yMax - tool.yMax - 2);
        var ctrl = app.ControllerData;
        if (ctrl == null)
        {
            Gui.Label(new Rect(body.x, body.y + body.height * 0.35f, body.width, 20), "No animator controller selected", Theme.TextDim, TextAlign.Center, 12);
            if (Gui.Button(new Rect(body.center.x - 78, body.y + body.height * 0.35f + 28, 156, 22), "Create Animator Controller", false, ButtonStyle.Primary, "animctrl/create")) app.CreateNewAnimatorController();
            return;
        }

        var clips = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Animation).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();

        // ---- left column: parameters + states
        float leftW = Mathf.Clamp(body.width * 0.31f, 150f, 204f);
        var left = new Rect(body.x, body.y, leftW, body.height);
        D.Rect(left, Color.Hex(0x272727));
        D.Rect(new Rect(left.xMax - 1, left.y, 1, left.height), Theme.Border);
        float contentH = 54f + ctrl.Parameters.Count * 40f + 30f + app.ActiveControllerStates.Count * 23f + 12f;
        float ls = Gui.BeginScroll("animctrl-left", left, contentH);
        float lx = left.x + 4f, lw = leftW - 14f, ly = left.y + 4f - ls;

        // layer selector: Base + override layers + "+ Add Layer"
        var layerOpts = new List<string> { "Base" };
        foreach (var l in ctrl.Layers) if (l != null) layerOpts.Add(l.Name);
        layerOpts.Add("+ Add Layer");
        int curLayer = app.SelectedControllerLayer >= 0 && app.SelectedControllerLayer < ctrl.Layers.Count ? app.SelectedControllerLayer + 1 : 0;
        int pickedLayer = Gui.Dropdown(new Rect(lx, ly, lw, 18), layerOpts.ToArray(), curLayer, MathF.Max(120f, lw + 20f), "animctrl/layer-select");
        if (pickedLayer != curLayer)
        {
            if (pickedLayer == layerOpts.Count - 1) app.AddControllerLayer();
            else app.SwitchControllerLayer(pickedLayer - 1);
        }
        ly += 23f;

        Gui.Label(new Rect(lx, ly, lw - 22, 18), "Parameters", Theme.TextBright, TextAlign.Left, 11);
        if (Gui.Button(new Rect(lx + lw - 20, ly - 1, 18, 18), "+", false, ButtonStyle.Normal, "animctrl/add-param"))
        {
            ctrl.AddParameter(ControllerParameterType.Float);
            app.SaveController();
        }
        ly += 21f;
        for (int pi = 0; pi < ctrl.Parameters.Count; pi++)
        {
            var p = ctrl.Parameters[pi];
            string nm = p.Name;
            if (Gui.TextField(new Rect(lx, ly, lw - 20, 18), ref nm, "Name", $"animctrl/param/{pi}/name") && nm != p.Name)
            {
                if (ctrl.RenameParameter(p.Name, nm)) app.SaveController();
            }
            if (Gui.Button(new Rect(lx + lw - 17, ly, 17, 18), "x", false, ButtonStyle.Normal, $"animctrl/param/{pi}/del"))
            {
                ctrl.RemoveParameter(p.Name);
                app.SelectedControllerTransition = -1;
                app.SaveController();
                break;
            }
            ly += 20f;
            int ptype = (int)p.Type;
            int newType = Gui.Dropdown(new Rect(lx, ly, 70, 17), AgParamTypes, ptype, 90, $"animctrl/param/{pi}/type");
            if (newType != ptype)
            {
                p.Type = (ControllerParameterType)newType;
                if (p.Type == ControllerParameterType.Int) p.DefaultValue = MathF.Round(p.DefaultValue);
                else if (p.Type == ControllerParameterType.Bool) p.DefaultValue = p.DefaultValue != 0f ? 1f : 0f;
                else if (p.Type == ControllerParameterType.Trigger) p.DefaultValue = 0f;
                app.SaveController();
            }
            var defR = new Rect(lx + 74f, ly, lw - 74f, 17f);
            if (p.Type == ControllerParameterType.Trigger) Gui.Label(defR, "auto reset", Theme.TextDim, TextAlign.Left, 10);
            else if (p.Type == ControllerParameterType.Bool)
            {
                bool bv = p.DefaultValue != 0f;
                if (Gui.Toggle(new Rect(defR.x, defR.y, 16, 16), ref bv, $"animctrl/param/{pi}/defbool") && bv != (p.DefaultValue != 0f))
                {
                    p.DefaultValue = bv ? 1f : 0f;
                    app.SaveController();
                }
                Gui.Label(new Rect(defR.x + 20, defR.y, defR.width - 20, 17), "default", Theme.TextDim, TextAlign.Left, 10);
            }
            else
            {
                float dv = p.DefaultValue;
                if (Gui.FloatField(defR, ref dv, 0.01f, "0.##", $"animctrl/param/{pi}/def"))
                {
                    p.DefaultValue = p.Type == ControllerParameterType.Int ? MathF.Round(dv) : dv;
                    app.SaveController();
                }
            }
            ly += 20f;
        }

        ly += 6f;
        Gui.Label(new Rect(lx, ly, lw - 22, 18), "States", Theme.TextBright, TextAlign.Left, 11);
        if (Gui.Button(new Rect(lx + lw - 20, ly - 1, 18, 18), "+", false, ButtonStyle.Normal, "animctrl/add-state"))
        {
            app.ActiveAddState();
            app.SelectedControllerState = app.ActiveControllerStates.Count - 1;
            app.SelectedControllerTransition = -1;
            _agAny = false;
            app.SaveController();
        }
        ly += 21f;
        for (int si = 0; si < app.ActiveControllerStates.Count; si++)
        {
            var st = app.ActiveControllerStates[si];
            var row = new Rect(lx, ly, lw - 18, 20);
            bool sel = app.SelectedControllerState == si && !_agAny;
            bool hover = Gui.Hover(row);
            if (sel) D.Rect(row, Theme.Selection, 2f);
            else if (hover) D.Rect(row, new Color(1, 1, 1, 0.06f), 2f);
            Gui.LabelClipped(new Rect(row.x + 4, row.y, row.width - 26, 20), st.Name, sel ? Theme.SelectionText : Theme.Text, TextAlign.Left, 11);
            if (app.ActiveControllerDefaultState == st.Name) Gui.Label(new Rect(row.xMax - 18, row.y, 16, 20), "D", Theme.Yellow, TextAlign.Center, 10);
            if (hover && In.LeftPressed)
            {
                Gui.Pressed(row);
                app.SelectedControllerState = si; app.SelectedControllerTransition = -1; _agAny = false;
                if (!app.ControllerPreviewPlaying) app.PreviewControllerState(st.Name);
            }
            if (app.ActiveControllerStates.Count > 1 && Gui.Button(new Rect(lx + lw - 16, ly, 16, 20), "x", false, ButtonStyle.Normal, $"animctrl/state-del/{si}"))
            {
                app.ActiveRemoveState(st.Name);
                app.SelectedControllerState = app.ActiveControllerStates.Count > 0 ? Math.Min(si, app.ActiveControllerStates.Count - 1) : -1;
                app.SelectedControllerTransition = -1;
                app.SaveController();
                break;
            }
            ly += 23f;
        }
        Gui.EndScroll("animctrl-left", left);

        // ---- right column: graph (top) + details (bottom)
        var right = new Rect(left.xMax + 1, body.y, body.xMax - left.xMax - 1, body.height);
        float graphH = Mathf.Clamp(right.height * 0.44f, 68f, 420f);
        var canvas = new Rect(right.x, right.y, right.width, graphH);
        D.Rect(canvas, Color.Hex(0x1B1B1B));
        D.Rect(new Rect(canvas.x, canvas.yMax - 1, canvas.width, 1), Theme.Border);
        DrawAnimatorGraph(app, canvas, ctrl);
        var det = new Rect(right.x, canvas.yMax, right.width, MathF.Max(20f, right.yMax - canvas.yMax));
        DrawAnimatorDetails(app, det, ctrl, clips);
    }

    static void DrawAnimatorGraph(EditorApp app, Rect canvas, AnimatorControllerData ctrl)
    {
        Gui.PushClip(canvas);
        var anyRect = new Rect(canvas.x + 6f, canvas.y + 6f, 72f, 22f);
        bool anySel = _agAny;
        Color lineCol = Color.Hex(0x7F93A8);

        // transitions (drawn under the boxes)
        for (int ti = 0; ti < app.ActiveControllerTransitions.Count; ti++)
        {
            var t = app.ActiveControllerTransitions[ti];
            int fi = t.FromState == ControllerTransition.AnyState ? -1 : app.ActiveFindState(t.FromState);
            int tti = app.ActiveFindState(t.ToState);
            if (tti < 0 && t.FromState != ControllerTransition.AnyState) continue;
            Vector2 a, b;
            Rect toBox = default; bool hasToBox = false;
            if (t.FromState == ControllerTransition.AnyState) a = anyRect.center;
            else { if (fi < 0) continue; a = AgStateRect(canvas, app.ActiveControllerStates[fi]).center; }
            if (tti >= 0) { toBox = AgStateRect(canvas, app.ActiveControllerStates[tti]); b = toBox.center; hasToBox = true; }
            else b = anyRect.center;
            bool sel = app.SelectedControllerTransition == ti && ((t.FromState == ControllerTransition.AnyState) == _agAny);
            Color col = sel ? Theme.Accent : lineCol;
            if (t.FromState != ControllerTransition.AnyState && fi == tti)
            {
                // self loop above the box
                var box = AgStateRect(canvas, app.ActiveControllerStates[fi]);
                Vector2 p0 = new(box.x + 30, box.y), p1 = new(box.x + 30, box.y - 14), p2 = new(box.x + 76, box.y - 14), p3 = new(box.x + 76, box.y);
                D.Line(p0, p1, 1.5f, col); D.Line(p1, p2, 1.5f, col); D.Line(p2, p3, 1.5f, col);
                D.Triangle(new Vector2(p3.x - 4, p3.y - 2), new Vector2(p3.x + 4, p3.y - 2), new Vector2(p3.x, p3.y + 3), col);
                continue;
            }
            Vector2 dir = new(b.x - a.x, b.y - a.y);
            float len = MathF.Sqrt(dir.x * dir.x + dir.y * dir.y);
            if (len < 1f) continue;
            Vector2 n = new(dir.x / len, dir.y / len);
            Vector2 end = new(b.x - n.x * 26f, b.y - n.y * 26f);
            Vector2 start = new(a.x + n.x * 14f, a.y + n.y * 14f);
            D.Line(start, end, sel ? 2.0f : 1.4f, col);
            Vector2 perp = new(-n.y, n.x);
            D.Triangle(new Vector2(end.x + n.x * 6f, end.y + n.y * 6f), new Vector2(end.x - n.x * 2f + perp.x * 4f, end.y - n.y * 2f + perp.y * 4f), new Vector2(end.x - n.x * 2f - perp.x * 4f, end.y - n.y * 2f - perp.y * 4f), col);
        }

        // any-state node
        D.Rect(anyRect, anySel ? Color.Hex(0x3A4A5A) : Color.Hex(0x262626), 4f);
        D.Border(anyRect, anySel ? Theme.Accent : Color.Hex(0x555555), 4f, anySel ? 1.5f : 1f);
        Gui.Label(new Rect(anyRect.x, anyRect.y, anyRect.width, anyRect.height), "Any State", anySel ? Theme.TextBright : Theme.TextDim, TextAlign.Center, 10);
        if (Gui.Hover(anyRect) && In.LeftPressed)
        {
            Gui.Pressed(anyRect);
            _agAny = true; app.SelectedControllerTransition = -1; _agDragState = -1;
        }

        // state boxes
        int hoverState = -1;
        for (int i = 0; i < app.ActiveControllerStates.Count; i++)
        {
            var st = app.ActiveControllerStates[i];
            var box = AgStateRect(canvas, st);
            if (Gui.HoverRaw(box)) hoverState = i;
        }
        if (hoverState >= 0 && In.LeftPressed && _agDragState < 0)
        {
            var st = app.ActiveControllerStates[hoverState];
            var box = AgStateRect(canvas, st);
            Gui.Pressed(box);
            app.SelectedControllerState = hoverState;
            app.SelectedControllerTransition = -1;
            _agAny = false;
            _agDragState = hoverState;
            _agDragOffset = new Vector2(In.MousePos.x - box.x, In.MousePos.y - box.y);
            _agDragMoved = false;
            if (!app.ControllerPreviewPlaying) app.PreviewControllerState(st.Name);
        }
        if (_agDragState >= 0 && In.LeftDown && _agDragState < app.ActiveControllerStates.Count)
        {
            var st = app.ActiveControllerStates[_agDragState];
            st.X = Mathf.Clamp(In.MousePos.x - canvas.x - _agDragOffset.x, 4f, MathF.Max(4f, canvas.width - AgBoxW - 4f));
            st.Y = Mathf.Clamp(In.MousePos.y - canvas.y - _agDragOffset.y, 4f, MathF.Max(4f, canvas.height - AgBoxH - 4f));
            _agDragMoved = true;
        }

        for (int i = 0; i < app.ActiveControllerStates.Count; i++)
        {
            var st = app.ActiveControllerStates[i];
            var box = AgStateRect(canvas, st);
            bool sel = app.SelectedControllerState == i && !_agAny;
            bool current = app.ControllerPreviewRuntime != null && app.ControllerPreviewStateName(app.SelectedControllerLayer) == st.Name;
            bool isDefault = app.ActiveControllerDefaultState == st.Name;
            D.Rect(box, sel ? Color.Hex(0x3A4A5A) : Color.Hex(0x2A2A2A), 5f);
            D.Border(box, current ? Color.Hex(0x54B45A) : (sel ? Theme.Accent : Color.Hex(0x565656)), 5f, sel || current ? 1.5f : 1f);
            if (isDefault) D.Rect(new Rect(box.x + 3f, box.y + 6f, 3f, box.height - 12f), Theme.Accent, 1.5f);
            Gui.LabelClipped(new Rect(box.x + 9f, box.y + 3f, box.width - 13f, 16f), st.Name, sel || current ? Theme.TextBright : Theme.Text, TextAlign.Left, 11);
            Gui.LabelClipped(new Rect(box.x + 9f, box.y + 20f, box.width - 13f, 14f), AgMotionTag(st.Motion.Type) + (isDefault ? " · default" : ""), Theme.TextDim, TextAlign.Left, 9);
        }
        Gui.PopClip();
    }

    static void DrawAnimatorDetails(EditorApp app, Rect det, AnimatorControllerData ctrl, List<AssetEntry> clips)
    {
        D.Rect(det, Color.Hex(0x232323));
        float estH = 460f;
        int si = app.SelectedControllerState;
        bool hasState = si >= 0 && si < app.ActiveControllerStates.Count;
        int ti = app.SelectedControllerTransition;
        bool hasTr = ti >= 0 && ti < app.ActiveControllerTransitions.Count;
        if (hasTr)
        {
            estH = 230f + app.ActiveControllerTransitions[ti].Conditions.Count * 44f;
        }
        else if (hasState)
        {
            estH = 260f + app.ActiveControllerStates[si].Motion.BlendClips.Count * 42f + app.ActiveControllerTransitions.Count * 22f + 40f;
        }
        if (app.ActiveControllerLayer != null) estH += 150f;
        float scroll = Gui.BeginScroll("animctrl-details", det, estH);
        float x = det.x + 6f, w = det.width - 12f, y = det.y + 4f - scroll;
        bool commit = false;

        void Header(string text, float h = 18f) { Gui.LabelClipped(new Rect(x, y, w, h), text, Theme.TextBright, TextAlign.Left, 11); y += h; }
        Rect Row(float h = 20f) { var r = new Rect(x, y, w, h); y += h + 2f; return r; }
        void Labelled(string label, float h, Action<Rect> field)
        {
            var row = Row(h);
            Gui.Label(new Rect(row.x, row.y, 56, row.height), label, Theme.TextDim, TextAlign.Left, 10);
            field(new Rect(row.x + 58, row.y, row.width - 58, row.height));
        }

        var activeLayer = app.ActiveControllerLayer;
        if (activeLayer != null)
        {
            Header("Layer");
            Labelled("Name", 20, fr =>
            {
                string nm = activeLayer.Name;
                if (Gui.TextField(fr, ref nm, "Layer name", "animctrl/layer/name") && nm != activeLayer.Name)
                {
                    nm = nm?.Trim() ?? "";
                    if (nm.Length > 0 && !ctrl.Layers.Any(l => l != activeLayer && l.Name == nm)) { activeLayer.Name = nm; commit = true; }
                }
            });
            Labelled("Mode", 20, fr =>
            {
                int m = (int)activeLayer.Mode;
                int nm = Gui.Dropdown(fr, AgLayerModes, m, 110, "animctrl/layer/mode");
                if (nm != m && nm >= 0 && nm < AgLayerModes.Length) { activeLayer.Mode = (ControllerLayerMode)nm; commit = true; }
            });
            Labelled("Weight", 20, fr =>
            {
                float wv = activeLayer.Weight;
                if (Gui.FloatField(fr, ref wv, 0.01f, "0.##", "animctrl/layer/weight")) { activeLayer.Weight = Mathf.Clamp01(wv); commit = true; }
            });
            {
                var row = Row(20f);
                bool sp = activeLayer.SyncPhase;
                if (Gui.Toggle(new Rect(row.x, row.y + 2, 16, 16), ref sp, "animctrl/layer/sync") && sp != activeLayer.SyncPhase) { activeLayer.SyncPhase = sp; commit = true; }
                Gui.Label(new Rect(row.x + 22, row.y, row.width - 22, 20), "Sync Phase to Base Layer", Theme.Text, TextAlign.Left, 10);
            }
            Labelled("Mask", 20, fr =>
            {
                string ms = string.Join(", ", activeLayer.Mask);
                if (Gui.TextField(fr, ref ms, "subtree joint paths (comma separated)", "animctrl/layer/mask"))
                {
                    activeLayer.Mask.Clear();
                    foreach (var part in (ms ?? "").Split(','))
                    {
                        string q = part.Trim();
                        if (q.Length > 0) activeLayer.Mask.Add(q);
                    }
                    commit = true;
                }
            });
            Gui.LabelClipped(new Rect(x, y, w, 15), "Mask: subtree root joint paths (empty = whole skeleton)", Theme.TextDim, TextAlign.Left, 9);
            y += 17f;
            if (Gui.Button(new Rect(x, y, 92, 20), "Remove Layer", false, ButtonStyle.Normal, "animctrl/layer/remove"))
            {
                app.RemoveActiveControllerLayer();
                Gui.EndScroll("animctrl-details", det);
                return;
            }
            y += 24f;
        }

        if (hasTr && ((app.ActiveControllerTransitions[ti].FromState == ControllerTransition.AnyState && _agAny) || (!_agAny && hasState && app.ActiveControllerTransitions[ti].FromState == app.ActiveControllerStates[si].Name)))
        {
            var t = app.ActiveControllerTransitions[ti];
            Header("Transition");
            Labelled("From", 20, fr => Gui.LabelClipped(fr, t.FromState == ControllerTransition.AnyState ? "Any State" : t.FromState, Theme.Text, TextAlign.Left, 11));
            Labelled("To", 20, fr =>
            {
                var names = app.ActiveControllerStates.Select(s => s.Name).ToArray();
                int sel = Array.IndexOf(names, t.ToState);
                if (names.Length == 0) { Gui.LabelClipped(fr, "(no states)", Theme.TextDim, TextAlign.Left, 11); return; }
                int np = Gui.Dropdown(fr, names, sel < 0 ? 0 : sel, MathF.Max(140f, fr.width), "animctrl/tr/to");
                if (np != sel && np >= 0 && np < names.Length) { t.ToState = names[np]; commit = true; }
            });
            Labelled("Fade", 20, fr =>
            {
                float d = t.Duration;
                if (Gui.FloatField(fr, ref d, 0.005f, "0.##", "animctrl/tr/dur")) { t.Duration = MathF.Max(0f, d); commit = true; }
            });
            if (t.FromState != ControllerTransition.AnyState)
            {
                Labelled("Exit Time", 20, fr =>
                {
                    bool ht = t.HasExitTime;
                    if (Gui.Toggle(new Rect(fr.x, fr.y + 1, 16, 16), ref ht, "animctrl/tr/has-exit") && ht != t.HasExitTime) { t.HasExitTime = ht; commit = true; }
                    if (t.HasExitTime)
                    {
                        float ex = t.ExitTime;
                        if (Gui.FloatField(new Rect(fr.x + 54, fr.y, MathF.Max(30f, fr.width - 54), 20), ref ex, 0.005f, "0.##", "animctrl/tr/exit")) { t.ExitTime = Mathf.Clamp01(ex); commit = true; }
                    }
                    else Gui.Label(new Rect(fr.x + 22, fr.y, 120, 20), "transition immediately when conditions pass", Theme.TextDim, TextAlign.Left, 9);
                });
            }
            else
            {
                bool cs = t.CanTransitionToSelf;
                if (Gui.Toggle(new Rect(x, y + 1, 16, 16), ref cs, "animctrl/tr/self") && cs != t.CanTransitionToSelf) { t.CanTransitionToSelf = cs; commit = true; }
                Gui.Label(new Rect(x + 22, y, w - 22, 20), "Can Transition To Self", Theme.Text, TextAlign.Left, 11);
                y += 22f;
            }
            y += 2f;
            Gui.LabelClipped(new Rect(x, y, w - 72, 18), "Conditions (AND)", Theme.TextBright, TextAlign.Left, 11);
            if (ctrl.Parameters.Count > 0 && Gui.Button(new Rect(x + w - 68, y - 1, 68, 18), "+ Condition", false, ButtonStyle.Normal, "animctrl/tr/add-cond"))
            {
                t.Conditions.Add(new ControllerCondition { Parameter = ctrl.Parameters[0].Name, Mode = ControllerConditionMode.If, Threshold = 0f });
                commit = true;
            }
            y += 20f;
            for (int ci = 0; ci < t.Conditions.Count; ci++)
            {
                var c = t.Conditions[ci];
                var row = Row(20f);
                float delW = 16f, modeW = MathF.Min(72f, MathF.Max(44f, (w - 24f) * 0.38f));
                float parW = MathF.Min(150f, MathF.Max(40f, w - delW - modeW - 10f));
                string np = ParamPicker(ctrl, c.Parameter, new Rect(row.x, row.y, parW, 20), $"animctrl/tr/cond/{ci}/param", false, false);
                if (np != c.Parameter) { c.Parameter = np; commit = true; }
                int mode = (int)c.Mode;
                int nm = Gui.Dropdown(new Rect(row.x + parW + 4, row.y, modeW, 20), AgCondModes, mode, 90, $"animctrl/tr/cond/{ci}/mode");
                if (nm != mode) { c.Mode = (ControllerConditionMode)nm; commit = true; }
                if (Gui.Button(new Rect(row.x + parW + modeW + 8, row.y, delW, 20), "x", false, ButtonStyle.Normal, $"animctrl/tr/cond/{ci}/del"))
                {
                    t.Conditions.RemoveAt(ci); commit = true; break;
                }
                if (c.Mode != ControllerConditionMode.If && c.Mode != ControllerConditionMode.IfNot)
                {
                    var thr = Row(20f);
                    Gui.Label(new Rect(thr.x, thr.y, 56, 20), "Threshold", Theme.TextDim, TextAlign.Left, 10);
                    float tv = c.Threshold;
                    if (Gui.FloatField(new Rect(thr.x + 58, thr.y, thr.width - 58, 20), ref tv, 0.01f, "0.##", $"animctrl/tr/cond/{ci}/thr")) { c.Threshold = tv; commit = true; }
                }
            }
            y += 4f;
            if (Gui.Button(new Rect(x, y, 116, 20), "Delete Transition", false, ButtonStyle.Normal, "animctrl/tr/delete"))
            {
                app.ActiveControllerTransitions.RemoveAt(ti);
                app.SelectedControllerTransition = -1; _agAny = false;
                commit = true; t = null;
            }
            if (commit) app.SaveController();
            Gui.EndScroll("animctrl-details", det);
            return;
        }

        if (!hasState)
        {
            Gui.LabelClipped(new Rect(x, y, w, 20), "Select a state or Any State in the graph", Theme.TextDim, TextAlign.Left, 11);
            Gui.EndScroll("animctrl-details", det);
            return;
        }

        var st = app.ActiveControllerStates[si];
        Header("State");
        Labelled("Name", 20, fr =>
        {
            string nm = st.Name;
            if (Gui.TextField(fr, ref nm, "State name", "animctrl/state/name") && nm != st.Name)
            {
                if (app.ActiveRenameState(st.Name, nm)) { app.SelectedControllerTransition = -1; commit = true; }
            }
        });
        Labelled("Motion", 20, fr =>
        {
            int mt = (int)st.Motion.Type;
            int nm = Gui.Dropdown(fr, AgMotionNames, mt, 130, "animctrl/state/motion");
            if (nm != mt && nm >= 0 && nm < AgMotionNames.Length)
            {
                st.Motion.Type = (ControllerMotionType)nm;
                if (st.Motion.Type != ControllerMotionType.Clip)
                {
                    if (string.IsNullOrEmpty(st.Motion.Parameter) || ctrl.FindParameter(st.Motion.Parameter) < 0)
                        st.Motion.Parameter = ctrl.Parameters.FirstOrDefault(p => p.Type == ControllerParameterType.Float || p.Type == ControllerParameterType.Int)?.Name ?? "";
                    if (st.Motion.Type == ControllerMotionType.BlendTree2D && (string.IsNullOrEmpty(st.Motion.ParameterY) || ctrl.FindParameter(st.Motion.ParameterY) < 0))
                        st.Motion.ParameterY = st.Motion.Parameter;
                    if (st.Motion.BlendClips.Count == 0 && clips.Count > 0)
                        st.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = clips[0].Guid, Threshold = 0f, X = 0f, Y = 0f });
                }
                commit = true;
            }
        });
        if (st.Motion.Type == ControllerMotionType.Clip)
        {
            Labelled("Clip", 20, fr =>
            {
                string ng = ClipPicker(clips, st.Motion.ClipGuid, fr, "animctrl/state/clip");
                if (ng != st.Motion.ClipGuid) { st.Motion.ClipGuid = ng; commit = true; }
            });
        }
        else
        {
            Labelled(st.Motion.Type == ControllerMotionType.BlendTree2D ? "Param X" : "Parameter", 20, fr =>
            {
                string np = ParamPicker(ctrl, st.Motion.Parameter, fr, "animctrl/state/param", true);
                if (np != st.Motion.Parameter) { st.Motion.Parameter = np; commit = true; }
            });
            if (st.Motion.Type == ControllerMotionType.BlendTree2D)
            {
                Labelled("Param Y", 20, fr =>
                {
                    string np = ParamPicker(ctrl, st.Motion.ParameterY, fr, "animctrl/state/paramy", true);
                    if (np != st.Motion.ParameterY) { st.Motion.ParameterY = np; commit = true; }
                });
            }
            Gui.LabelClipped(new Rect(x, y, w, 16), st.Motion.Type == ControllerMotionType.BlendTree2D ? "Blend Clips (X / Y positions)" : "Blend Clips (thresholds)", Theme.TextDim, TextAlign.Left, 10);
            y += 18f;
            for (int ci = 0; ci < st.Motion.BlendClips.Count; ci++)
            {
                var bc = st.Motion.BlendClips[ci];
                if (st.Motion.Type == ControllerMotionType.BlendTree1D)
                {
                    var row = Row(20f);
                    float delW = 16f, thrW = 38f;
                    string ng = ClipPicker(clips, bc.ClipGuid, new Rect(row.x, row.y, MathF.Max(30f, row.width - delW - thrW - 4f), 20), $"animctrl/blend/{ci}/clip");
                    if (ng != bc.ClipGuid) { bc.ClipGuid = ng; commit = true; }
                    float tv = bc.Threshold;
                    if (Gui.FloatField(new Rect(row.xMax - delW - thrW - 2, row.y, thrW, 20), ref tv, 0.01f, "0.##", $"animctrl/blend/{ci}/thr")) { bc.Threshold = tv; commit = true; }
                    if (Gui.Button(new Rect(row.xMax - delW, row.y, delW, 20), "x", false, ButtonStyle.Normal, $"animctrl/blend/{ci}/del"))
                    {
                        st.Motion.BlendClips.RemoveAt(ci); commit = true; break;
                    }
                }
                else
                {
                    var row1 = Row(20f);
                    float delW = 16f;
                    string ng = ClipPicker(clips, bc.ClipGuid, new Rect(row1.x, row1.y, MathF.Max(30f, row1.width - delW - 2f), 20), $"animctrl/blend/{ci}/clip");
                    if (ng != bc.ClipGuid) { bc.ClipGuid = ng; commit = true; }
                    if (Gui.Button(new Rect(row1.xMax - delW, row1.y, delW, 20), "x", false, ButtonStyle.Normal, $"animctrl/blend/{ci}/del"))
                    {
                        st.Motion.BlendClips.RemoveAt(ci); commit = true; break;
                    }
                    var row2 = Row(20f);
                    Gui.Label(new Rect(row2.x, row2.y, 12, 20), "X", Theme.TextDim, TextAlign.Left, 10);
                    float vx = bc.X;
                    if (Gui.FloatField(new Rect(row2.x + 14, row2.y, MathF.Max(24f, (row2.width - 44f) * 0.5f), 20), ref vx, 0.005f, "0.##", $"animctrl/blend/{ci}/x")) { bc.X = vx; commit = true; }
                    float fx = row2.x + 14 + MathF.Max(24f, (row2.width - 44f) * 0.5f) + 16f;
                    Gui.Label(new Rect(fx - 14, row2.y, 12, 20), "Y", Theme.TextDim, TextAlign.Left, 10);
                    float vy = bc.Y;
                    if (Gui.FloatField(new Rect(fx, row2.y, MathF.Max(24f, row2.xMax - fx), 20), ref vy, 0.005f, "0.##", $"animctrl/blend/{ci}/y")) { bc.Y = vy; commit = true; }
                }
            }
            if (Gui.Button(new Rect(x, y, 96, 20), "+ Blend Clip", false, ButtonStyle.Normal, "animctrl/blend/add"))
            {
                float nextThr = 0f;
                if (st.Motion.Type == ControllerMotionType.BlendTree1D && st.Motion.BlendClips.Count > 0) nextThr = st.Motion.BlendClips.Max(c => c.Threshold) + 1f;
                st.Motion.BlendClips.Add(new ControllerMotionClip { ClipGuid = clips.Count > 0 ? clips[0].Guid : "", Threshold = nextThr, X = 0f, Y = 0f });
                commit = true;
            }
            y += 24f;
        }
        Labelled("Speed", 20, fr =>
        {
            float v = st.Speed;
            if (Gui.FloatField(fr, ref v, 0.01f, "0.##", "animctrl/state/speed")) { st.Speed = v; commit = true; }
        });
        {
            var row = Row(20f);
            bool loop = st.Loop;
            if (Gui.Toggle(new Rect(row.x, row.y + 2, 16, 16), ref loop, "animctrl/state/loop") && loop != st.Loop) { st.Loop = loop; commit = true; }
            Gui.Label(new Rect(row.x + 22, row.y, 34, 20), "Loop", Theme.Text, TextAlign.Left, 11);
            if (app.ActiveControllerDefaultState != st.Name && Gui.Button(new Rect(row.x + 62, row.y, 76, 20), "Set Default", false, ButtonStyle.Normal, "animctrl/state/default"))
            {
                app.ActiveControllerDefaultState = st.Name; commit = true;
            }
        }
        y += 2f;
        Gui.LabelClipped(new Rect(x, y, w - 84, 18), "Transitions", Theme.TextBright, TextAlign.Left, 11);
        if (Gui.Button(new Rect(x + w - 80, y - 1, 80, 18), "+ Transition", false, ButtonStyle.Normal, "animctrl/tr/add"))
        {
            string to = app.ActiveControllerStates.Count > 1 ? app.ActiveControllerStates[(si + 1) % app.ActiveControllerStates.Count].Name : st.Name;
            var nt = app.ActiveAddTransition(st.Name, to);
            nt.Duration = 0.15f;
            app.SelectedControllerTransition = app.ActiveControllerTransitions.Count - 1;
            _agAny = false;
            commit = true;
        }
        y += 20f;
        for (int idx = 0; idx < app.ActiveControllerTransitions.Count;)
        {
            var t = app.ActiveControllerTransitions[idx];
            if (t.FromState != st.Name) { idx++; continue; }
            var row = Row(20f);
            bool sel = app.SelectedControllerTransition == idx && !_agAny;
            if (sel) D.Rect(row, Theme.Selection, 2f);
            string label = $"→ {t.ToState}   fade {t.Duration:0.##}s" + (t.Conditions.Count > 0 ? $" · {t.Conditions.Count} cond" : "") + (t.HasExitTime ? $" · exit {t.ExitTime:0.##}" : "");
            Gui.LabelClipped(new Rect(row.x + 4, row.y, row.width - 22, 20), label, sel ? Theme.SelectionText : Theme.Text, TextAlign.Left, 10);
            if (Gui.Hover(row) && In.LeftPressed) { Gui.Pressed(row); app.SelectedControllerTransition = idx; _agAny = false; }
            if (Gui.Button(new Rect(row.xMax - 16, row.y, 16, 20), "x", false, ButtonStyle.Normal, $"animctrl/tr/del/{idx}"))
            {
                app.ActiveControllerTransitions.RemoveAt(idx);
                app.SelectedControllerTransition = -1;
                commit = true; break;
            }
            idx++;
        }
        // Any-state transitions
        Gui.LabelClipped(new Rect(x, y, w - 84, 18), "Any State", Theme.TextBright, TextAlign.Left, 11);
        if (Gui.Button(new Rect(x + w - 80, y - 1, 80, 18), "+ Any State", false, ButtonStyle.Normal, "animctrl/tr/add-any"))
        {
            string to = app.ActiveControllerStates.Count > 1 ? app.ActiveControllerStates[(si + 1) % app.ActiveControllerStates.Count].Name : st.Name;
            var nt = app.ActiveAddTransition(ControllerTransition.AnyState, to);
            app.SelectedControllerTransition = app.ActiveControllerTransitions.Count - 1;
            _agAny = true;
            commit = true;
        }
        y += 20f;
        for (int idx = 0; idx < app.ActiveControllerTransitions.Count;)
        {
            var t = app.ActiveControllerTransitions[idx];
            if (t.FromState != ControllerTransition.AnyState) { idx++; continue; }
            var row = Row(20f);
            bool sel = app.SelectedControllerTransition == idx && _agAny;
            if (sel) D.Rect(row, Theme.Selection, 2f);
            string label = $"Any → {t.ToState}   fade {t.Duration:0.##}s" + (t.Conditions.Count > 0 ? $" · {t.Conditions.Count} cond" : "");
            Gui.LabelClipped(new Rect(row.x + 4, row.y, row.width - 22, 20), label, sel ? Theme.SelectionText : Theme.Text, TextAlign.Left, 10);
            if (Gui.Hover(row) && In.LeftPressed) { Gui.Pressed(row); app.SelectedControllerTransition = idx; _agAny = true; }
            if (Gui.Button(new Rect(row.xMax - 16, row.y, 16, 20), "x", false, ButtonStyle.Normal, $"animctrl/tr/del/{idx}"))
            {
                app.ActiveControllerTransitions.RemoveAt(idx);
                app.SelectedControllerTransition = -1;
                commit = true; break;
            }
            idx++;
        }

        if (commit) app.SaveController();
        Gui.EndScroll("animctrl-details", det);
    }
}
