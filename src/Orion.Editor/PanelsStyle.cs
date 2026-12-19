using Orion.UI;

namespace Orion.Editor;

/// <summary>Editor Style / Preferences window: live UI font size, accent and selection colours with a widget preview.</summary>
public static partial class Panels
{
    static readonly Color[] StyleAccentPresets =
    {
        Color.Hex(0x3B82D6), // Unity Blue (default)
        Color.Hex(0x1FA6A0), // Teal
        Color.Hex(0x3FA34D), // Green
        Color.Hex(0xD9A520), // Amber
        Color.Hex(0xE07B2E), // Orange
        Color.Hex(0xD9534F), // Red
        Color.Hex(0xC2479B), // Magenta
        Color.Hex(0x8A5CD6), // Violet
    };
    static readonly string[] StyleAccentPresetNames = { "Unity Blue (default)", "Teal", "Green", "Amber", "Orange", "Red", "Magenta", "Violet" };

    // preview widget state
    static bool _stylePreviewToggle = true;
    static float _stylePreviewValue = 0.5f, _stylePreviewSlider = 0.65f;

    const float StyleWinW = 540f;
    static readonly Dictionary<string, Rect> _styleParts = new();
    static bool _styleDrawn;
    /// <summary>Screen rects of the Editor Style window parts ("title", "close", "font-slider", "font-field", "accent", "selection", "preset:0..7", "reset", "close-btn") while the window is open (for automated tests).</summary>
    public static bool TryGetStylePart(string name, out Rect rect)
    {
        rect = default;
        return _styleDrawn && name != null && _styleParts.TryGetValue(name, out rect) && rect.width > 0;
    }
    public static int StyleAccentPresetCount => StyleAccentPresets.Length;
    public static Color StyleAccentPreset(int i) => StyleAccentPresets[Mathf.Clamp(i, 0, StyleAccentPresets.Length - 1)];

    static float StyleK => MathF.Max(1f, Gui.TextScale);   // dialog rows grow with the font size so text never clips
    static float StyleRowH => 24f * StyleK;
    // 48 + (42 + 42k) + (50 + 90k) + (88 + 86k) + 64
    static float StyleWinH => 292f + 218f * StyleK;

    static Rect StyleWindowRectFor(EditorApp app, int w, int h)
    {
        float ww = StyleWinW, wh = StyleWinH;
        if (!app.StyleWindowPlaced)
        {
            app.StyleWindowPos = new Vector2(MathF.Round((w - ww) * 0.5f), MathF.Round((h - wh) * 0.5f));
            app.StyleWindowPlaced = true;
        }
        app.StyleWindowPos = new Vector2(Mathf.Clamp(app.StyleWindowPos.x, 0, MathF.Max(0, w - ww)), Mathf.Clamp(app.StyleWindowPos.y, 0, MathF.Max(0, h - wh)));
        return new Rect(app.StyleWindowPos.x, app.StyleWindowPos.y, ww, wh);
    }

    static void DrawStyleWindow(EditorApp app, Rect r)
    {
        _styleDrawn = true;
        _styleParts.Clear();
        float k = StyleK;
        float rowH = StyleRowH;
        D.Shadow(r, 10f, 18f, new Color(0, 0, 0, 0.55f));
        D.Rect(r, Color.Hex(0x2E2E2E), 8f);
        D.Border(r, Theme.Border, 8f, 1f);

        // ---- title bar (drag to move; X / Esc closes)
        const float titleH = 38f;
        var title = new Rect(r.x, r.y, r.width, titleH);
        _styleParts["title"] = title;
        var closeX = new Rect(r.xMax - 34f, r.y + 7f, 24f, 24f);
        _styleParts["close"] = closeX;
        bool closeHover = Gui.Hover(closeX);
        bool titleHover = Gui.Hover(title) && !closeHover;
        if (closeHover) D.Rect(closeX, new Color(1f, 1f, 1f, 0.12f), 4f);
        if (titleHover && In.LeftPressed && !app.StyleDragging)
        {
            app.StyleDragging = true;
            app.StyleDragOffset = In.MousePos - new Vector2(r.x, r.y);
            Gui.Pressed(title);
        }
        if (app.StyleDragging)
        {
            if (In.LeftDown) app.StyleWindowPos = In.MousePos - app.StyleDragOffset;
            else app.StyleDragging = false;
        }
        Icons.Gear(new Rect(r.x + 14f, r.y + 11f, 16f, 16f), Theme.Accent);
        Gui.Label(new Rect(r.x + 38f, r.y, r.width - 84f, titleH), "Editor Style", Theme.TextBright, TextAlign.Left, 13);
        Icons.Close(new Rect(closeX.x + 5f, closeX.y + 5f, 14f, 14f), closeHover ? Color.white : Theme.TextDim);
        D.Rect(new Rect(r.x + 1f, r.y + titleH - 1f, r.width - 2f, 1f), Theme.Border);
        bool closeClicked = false;
        if (closeHover && In.LeftPressed) { closeClicked = true; Gui.ConsumeClick(); }
        if (!Gui.PopupOpen && !Gui.IsEditing && In.KeyPressed(UIKey.Escape)) { app.CloseEditorStyle(); return; }

        float pad = 18f;
        float bodyX = r.x + pad, bodyW = r.width - pad * 2f;
        float y = r.y + titleH + 10f;
        float labelW = 112f;

        void Section(string text, ref float yy)
        {
            Gui.Label(new Rect(bodyX + 2f, yy, bodyW, 18f), text, Theme.TextDim, TextAlign.Left, 10);
            yy += 19f;
            D.Rect(new Rect(bodyX, yy, bodyW, 1f), Theme.Border);
            yy += 8f;
        }

        // ---------------- Typography
        Section("TYPOGRAPHY", ref y);
        {
            var row = new Rect(bodyX, y, bodyW, rowH);
            Gui.Label(new Rect(row.x + 2f, row.y, labelW, row.height), "Font Size", Theme.Text, TextAlign.Left, 12);
            float fieldW = 54f, unitW = 20f, gap = 8f;
            var sliderR = new Rect(row.x + labelW, row.y + 2f, row.width - labelW - fieldW - unitW - gap * 2f, row.height - 4f);
            _styleParts["font-slider"] = sliderR;
            float fsv = app.StyleFontSize;
            if (Gui.Slider(sliderR, ref fsv, EditorApp.StyleFontMin, EditorApp.StyleFontMax, "style/font-slider", 1f))
                app.SetEditorFontSize((int)MathF.Round(fsv));
            var fieldR = new Rect(sliderR.xMax + gap, row.y + 1f, fieldW, row.height - 4f);
            _styleParts["font-field"] = fieldR;
            float fv = app.StyleFontSize;
            if (Gui.FloatField(fieldR, ref fv, 0.06f, "0", "style/font-size"))
                app.SetEditorFontSize((int)MathF.Round(Mathf.Clamp(fv, EditorApp.StyleFontMin, EditorApp.StyleFontMax)));
            Gui.Label(new Rect(fieldR.xMax + 4f, row.y, unitW + 6f, row.height), "px", Theme.TextDim, TextAlign.Left, 11);
            y += rowH + 2f;
            Gui.Label(new Rect(bodyX + 2f, y, bodyW, 16f * k), $"Scales every piece of editor UI text ({EditorApp.StyleFontMin} – {EditorApp.StyleFontMax} px, default {Theme.DefaultFontSize}).", Theme.TextDim, TextAlign.Left, 10);
            y += 18f * k + 12f;
        }

        // ---------------- Colors
        Section("COLORS", ref y);
        {
            var row = new Rect(bodyX, y, bodyW, rowH);
            Gui.Label(new Rect(row.x + 2f, row.y, labelW, row.height), "Accent Color", Theme.Text, TextAlign.Left, 12);
            var accR = new Rect(row.x + labelW, row.y + 1f, 208f, row.height - 4f);
            _styleParts["accent"] = accR;
            var acc = app.StyleAccent;
            if (Gui.ColorField(accR, ref acc, false, "style/accent")) app.SetStyleAccent(acc);
            y += rowH + 4f;

            row = new Rect(bodyX, y, bodyW, rowH);
            Gui.Label(new Rect(row.x + 2f, row.y, labelW, row.height), "Selection Color", Theme.Text, TextAlign.Left, 12);
            var selR = new Rect(row.x + labelW, row.y + 1f, 208f, row.height - 4f);
            _styleParts["selection"] = selR;
            var sel = app.StyleSelection;
            if (Gui.ColorField(selR, ref sel, false, "style/selection")) app.SetStyleSelection(sel);
            y += rowH + 4f;

            row = new Rect(bodyX, y, bodyW, rowH);
            Gui.Label(new Rect(row.x + 2f, row.y, labelW, row.height), "Accent Presets", Theme.Text, TextAlign.Left, 12);
            float sw = 22f * MathF.Max(1f, k * 0.9f), sgap = 9f;
            string hoverName = null;
            for (int i = 0; i < StyleAccentPresets.Length; i++)
            {
                var pc = StyleAccentPresets[i];
                var cell = new Rect(row.x + labelW + i * (sw + sgap), row.y + (row.height - sw) * 0.5f, sw, sw);
                _styleParts["preset:" + i] = cell;
                bool hover = Gui.Hover(cell);
                bool current = MathF.Abs(pc.r - app.StyleAccent.r) < 0.01f && MathF.Abs(pc.g - app.StyleAccent.g) < 0.01f && MathF.Abs(pc.b - app.StyleAccent.b) < 0.01f;
                var ctr = cell.center; float rad = sw * 0.5f - 1.5f;
                if (current || hover) D.Ring(ctr, rad + 2.5f, current ? Color.white : new Color(1f, 1f, 1f, 0.55f), 2f);
                D.Circle(ctr, rad, pc);
                D.Ring(ctr, rad, new Color(0, 0, 0, 0.55f), 1f);
                if (current) D.Ring(ctr, rad - 4f, new Color(1f, 1f, 1f, 0.85f), 1.4f);
                if (hover && In.LeftPressed) { Gui.Pressed(cell); app.ApplyAccentPreset(pc); }
                if (hover) hoverName = StyleAccentPresetNames[i];
            }
            y += rowH + 2f;
            Gui.Label(new Rect(bodyX + 2f, y, bodyW, 16f * k),
                hoverName != null ? "Preset: " + hoverName + "  —  sets the accent and derives a matching selection highlight."
                                  : "Presets set the accent colour and derive a matching selection highlight.",
                Theme.TextDim, TextAlign.Left, 10);
            y += 18f * k + 12f;
        }

        // ---------------- Preview
        Section("PREVIEW", ref y);
        {
            float ph = 60f + 86f * k;
            var card = new Rect(bodyX, y, bodyW, ph);
            D.Rect(card, Color.Hex(0x242424), 5f);
            D.Border(card, Theme.Border, 5f, 1f);
            float px = card.x + 12f, pw = card.width - 24f;
            float py = card.y + 10f;

            // selected row
            var selRow = new Rect(px, py, pw, 24f * k);
            D.Rect(selRow, Theme.Selection, 3f);
            Gui.LabelClipped(new Rect(selRow.x + 8f, selRow.y, selRow.width - 58f, selRow.height), "Selected row  ·  UI text at " + app.StyleFontSize + " px", Theme.SelectionText, TextAlign.Left, 12);
            D.Line(new Vector2(selRow.xMax - 22f, selRow.center.y), new Vector2(selRow.xMax - 17f, selRow.center.y + 5f), 2f, Theme.SelectionText);
            D.Line(new Vector2(selRow.xMax - 17f, selRow.center.y + 5f), new Vector2(selRow.xMax - 9f, selRow.center.y - 5f), 2f, Theme.SelectionText);
            py += selRow.height + 6f;

            // text line with accent bar
            var line = new Rect(px + 10f, py, pw - 10f, 20f * k);
            D.Rect(new Rect(px, py + 2f, 4f, line.height - 4f), Theme.Accent, 2f);
            string t1 = "Primary text";
            float tw1 = Gui.TextWidth(t1, 12);
            Gui.Label(new Rect(line.x, line.y, tw1 + 8f, line.height), t1, Theme.Text, TextAlign.Left, 12);
            Gui.LabelClipped(new Rect(line.x + tw1 + 10f, line.y, line.width - tw1 - 12f, line.height), "Secondary text  ·  dimmed hint", Theme.TextDim, TextAlign.Left, 11);
            py += line.height + 6f;

            // buttons + toggle
            float bh = 22f * k;
            if (Gui.Button(new Rect(px, py, 76f, bh), "Primary", false, ButtonStyle.Primary, "style-pv-btn")) { }
            var b2 = new Rect(px + 84f, py, 68f, bh);
            if (Gui.Button(b2, "Button", false, ButtonStyle.Normal, "style-pv-btn2")) { }
            var tg = new Rect(b2.xMax + 16f, py, 18f, bh);
            bool tgl = _stylePreviewToggle;
            if (Gui.Toggle(tg, ref tgl, "style-pv-toggle")) _stylePreviewToggle = tgl;
            Gui.Label(new Rect(tg.xMax + 4f, py, 80f, bh), "Toggle", Theme.Text, TextAlign.Left, 12);
            py += bh + 8f;

            // value field + slider
            float fw = (pw - 10f) * 0.5f;
            float pv = _stylePreviewValue;
            if (Gui.FloatField(new Rect(px, py + 2f, fw, 20f * k), ref pv, 0.01f, "0.##", "style-pv-float")) _stylePreviewValue = pv;
            float ps = _stylePreviewSlider;
            if (Gui.Slider(new Rect(px + fw + 10f, py + 2f, fw, 20f * k), ref ps, 0f, 1f, "style-pv-slider")) _stylePreviewSlider = ps;
        }

        // ---------------- footer buttons
        float footerY = r.yMax - pad - 28f;
        var resetR = new Rect(r.x + pad, footerY, 136f, 28f);
        _styleParts["reset"] = resetR;
        if (Gui.Button(resetR, "Reset to Defaults", false, ButtonStyle.Normal, "style/reset")) app.ResetEditorStyle();
        var doneR = new Rect(r.xMax - pad - 84f, footerY, 84f, 28f);
        _styleParts["close-btn"] = doneR;
        bool done = Gui.Button(doneR, "Close", false, ButtonStyle.Primary, "style/close");
        if (done || closeClicked) app.CloseEditorStyle();
    }
}
