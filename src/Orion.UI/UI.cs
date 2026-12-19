using System.Globalization;

namespace Orion.UI;

public enum TextAlign { Left, Center, Right }
public enum ButtonStyle { Normal, Flat, Toolbar, Primary }

/// <summary>
/// Orion's own immediate-mode UI library (Unity IMGUI inspired): layout cursors, SDF drawing, text, and the
/// widget set used by the editor (buttons, fields with drag-edit, toggles, dropdowns, scroll views, popups).
/// </summary>
public static class Gui
{
    public static UIDrawList Draw { get; private set; }
    public static UIInput In { get; private set; }
    public static FontAtlas Fonts { get; private set; }

    // ---- theme hooks (overridden by editor theme)
    public static Color ColText = Color.Hex(0xD6D6D6);
    public static Color ColTextDim = Color.Hex(0x9C9C9C);
    public static Color ColField = Color.Hex(0x1E1E1E);
    public static Color ColFieldBorder = Color.Hex(0x151515);
    public static Color ColFieldHover = Color.Hex(0x2A2A2A);
    public static Color ColButton = Color.Hex(0x4A4A4A);
    public static Color ColButtonHover = Color.Hex(0x565656);
    public static Color ColButtonPressed = Color.Hex(0x383838);
    public static Color ColAccent = Color.Hex(0x3A76C4);
    public static Color ColSelection = Color.Hex(0x2C5D87);
    public static Color ColPanel = Color.Hex(0x2C2C2C);
    public static Color ColPopup = Color.Hex(0x383838);
    public static Color ColPopupBorder = Color.Hex(0x1C1C1C);
    public static int FontSize = 12;
    public static int FontSizeSmall = 11;
    /// <summary>Global text scale driven by the editor style settings ("Font Size"). Every requested size is multiplied by this and rounded.</summary>
    public static float TextScale = 1f;
    /// <summary>Resolves a logical UI font size (0 = default FontSize) to actual glyph pixels with TextScale applied.</summary>
    public static int ResolveSize(int size) => Mathf.Max(6, (int)MathF.Round((size <= 0 ? FontSize : size) * TextScale));

    // ---- state
    static readonly List<Rect> _clipStack = new();
    static Rect _clip = UIDrawList.InfiniteClip;
    static float _time;
    static int _frame;

    sealed class PopupState { public string Id; public Rect Anchor; public Action<Rect> Content; public float Width, Height; public bool OpenUp; public int OpenFrame; }
    static PopupState _popup;
    static bool _inPopup, _popupClickConsumed;
    static bool _popupCloseRequested;
    /// <summary>Size of the UI surface this frame (set by the host in BeginFrame, used to keep popups on screen).</summary>
    static float _viewW, _viewH;

    static string _editId, _editText = "", _placeholder;
    static int _editCaret;
    static int _editNumericMode; // 0 text, 1 float

    static string _dragId;
    static float _dragStartX, _dragStartValue, _dragSpeed;
    static bool _dragMoved;

    static readonly List<Rect> _inputBlockers = new();
    public static void PushBlocker(Rect r) => _inputBlockers.Add(r);
    public static void PopBlocker() { if (_inputBlockers.Count > 0) _inputBlockers.RemoveAt(_inputBlockers.Count - 1); }
    static bool InputBlocked(Vector2 p)
    {
        for (int i = 0; i < _inputBlockers.Count; i++) if (_inputBlockers[i].Contains(p)) return true;
        return false;
    }

    public static bool PopupOpen => _popup != null;
    public static bool IsEditing => _editId != null;
    public static string EditingId => _editId;
    /// <summary>Text currently typed in the active inline editor (live, before commit).</summary>
    public static string EditingText => _editText;

    // ------------------------------------------------------------------ frame
    public static void BeginFrame(UIDrawList draw, UIInput input, FontAtlas fonts, double time, float viewW = 0, float viewH = 0)
    {
        Draw = draw; In = input; Fonts = fonts;
        _time = (float)time; _frame++;
        _viewW = viewW; _viewH = viewH;
        Draw.Clear();
        _clipStack.Clear(); _clip = UIDrawList.InfiniteClip; Draw.SetClip(_clip);
        _popupClickConsumed = false; _popupCloseRequested = false;
        _inputBlockers.Clear();
        if (!In.LeftDown && !In.LeftReleased) { _dragId = null; }
        if (_popup != null && In.KeyPressed(UIKey.Escape)) ClosePopup();
    }

    public static void EndFrame()
    {
        if (_popup != null)
        {
            _inPopup = true;
            var prevClip = _clip; _clip = UIDrawList.InfiniteClip; Draw.SetClip(_clip);
            var p = _popup;
            float w = p.Width;
            // keep the popup on screen: clamp horizontally; flip above the anchor when it would overflow the bottom edge
            float x = _viewW > 0 ? Mathf.Clamp(p.Anchor.x, 4f, MathF.Max(4f, _viewW - w - 4f)) : p.Anchor.x;
            float y = p.Anchor.yMax + 3f;
            if (p.Height > 0 && _viewH > 0 && y + p.Height > _viewH - 4f)
            {
                float above = p.Anchor.y - 3f - p.Height;
                y = above >= 4f ? above : MathF.Max(4f, _viewH - 4f - p.Height);
            }
            p.Content(new Rect(x, y, w, p.Height > 0 ? p.Height : 10f));
            if (In.LeftPressed && !_popupClickConsumed) _popupCloseRequested = true;
            if (_popupCloseRequested) _popup = null;
            _inPopup = false;
            _clip = prevClip; Draw.SetClip(_clip);
        }
    }

    /// <summary>Opens a popup below the anchor rect. Pass the content height so the popup can flip above the anchor / stay inside the window.</summary>
    public static void OpenPopup(string id, Rect anchor, float width, Action<Rect> content, float height = 0f)
    {
        _popup = new PopupState { Id = id, Anchor = anchor, Width = width, Content = content, Height = height, OpenFrame = _frame };
        _inPopup = false;
        _popupCloseRequested = false; // a freshly opened popup must survive a RequestPopupClose() issued earlier in the same frame
    }
    public static string PopupId => _popup?.Id;

    public static void ClosePopup()
    {
        _popup = null;
        // a popup-owned inline text editor cannot outlive its popup
        if (_editId != null) EndEdit();
    }

    /// <summary>Lets a widget drawn inside a popup ask the popup to close after this frame.</summary>
    public static void RequestPopupClose() => _popupCloseRequested = true;
    public static bool InPopup => _inPopup;

    // ------------------------------------------------------------------ helpers
    public static void PushClip(Rect r)
    {
        _clipStack.Add(_clip);
        _clip = _clip.Intersect(r);
        Draw.SetClip(_clip);
    }
    public static void PopClip()
    {
        // restore the clip that was active before the matching PushClip (the stack stores the previous clips)
        _clip = _clipStack.Count > 0 ? _clipStack[^1] : UIDrawList.InfiniteClip;
        if (_clipStack.Count > 0) _clipStack.RemoveAt(_clipStack.Count - 1);
        Draw.SetClip(_clip);
    }
    public static Rect CurrentClip => _clip;

    public static bool Hover(Rect r) => Hover(r, false);
    public static bool Hover(Rect r, bool ignorePopup)
    {
        if (_popup != null && !_inPopup && !ignorePopup) return false;
        // a popup opened by this frame's mouse press is inert for the rest of that frame: the click that opened it must not
        // also activate a row underneath the cursor (happens whenever a tall / flipped popup covers the widget that opened it)
        if (_inPopup && _popup != null && _popup.OpenFrame == _frame) return false;
        if (InputBlocked(In.MousePos)) return false;
        if (!_clip.Contains(In.MousePos)) return false;
        return r.Contains(In.MousePos);
    }
    public static bool HoverRaw(Rect r) => r.Contains(In.MousePos) && _clip.Contains(In.MousePos) && !InputBlocked(In.MousePos);

    /// <summary>True when a press happened inside r this frame (and UI is not blocked by a popup).</summary>
    public static bool Pressed(Rect r)
    {
        if (!Hover(r)) return false;
        if (In.LeftPressed) { ConsumeClick(); return true; }
        return false;
    }
    public static void ConsumeClick()
    {
        _popupClickConsumed = true;
        if (_dragId != null) { }
    }

    static bool PressedInternal(Rect r)
    {
        if (_popup != null && !_inPopup) return false;
        if (InputBlocked(In.MousePos)) return false;
        return In.LeftPressed && r.Contains(In.MousePos) && _clip.Contains(In.MousePos);
    }

    public static float TextWidth(string text, int size = 0) => Fonts.MeasureText(text, ResolveSize(size));
    public static float FontHeight(int size = 0) => Fonts.LineHeight(ResolveSize(size));

    public static void Box(Rect r, Color fill, Color border = default, float radius = 2f, float borderThickness = 1f)
    {
        if (fill.a > 0.001f) Draw.Rect(r, fill, radius);
        if (border.a > 0.001f) Draw.Border(r, border, radius, borderThickness);
    }

    public static void Label(Rect r, string text, Color color, TextAlign align = TextAlign.Left, int size = 0, bool clip = true, bool dropShadow = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        DrawText(r, text, color, align, size, clip, dropShadow, TextWidth(text, size));
    }

    public static void Label(Rect r, string text, TextAlign align = TextAlign.Left, int size = 0)
        => Label(r, text, ColText, align, size);

    static void DrawText(Rect r, string text, Color color, TextAlign align, int size, bool clip, bool dropShadow, float measuredWidth)
        => DrawTextResolved(r, text, color, align, ResolveSize(size), clip, dropShadow, measuredWidth);

    static void DrawTextResolved(Rect r, string text, Color color, TextAlign align, int size, bool clip, bool dropShadow, float measuredWidth)
    {
        float lineH = Fonts.LineHeight(size);
        float baseline = r.y + (r.height - lineH) * 0.5f + Fonts.Ascent(size);
        float x = align switch { TextAlign.Center => r.x + (r.width - measuredWidth) * 0.5f, TextAlign.Right => r.x + r.width - measuredWidth - 2f, _ => r.x + 2f };
        if (clip) PushClip(r);
        // Snap every glyph quad to whole pixels: the font atlas is sampled 1:1 at texel centres, so linear filtering
        // stays exact and the text renders crisp instead of blurring across fractional pixel boundaries.
        if (dropShadow)
        {
            float spen = x + 1f;
            for (int i = 0; i < text.Length; i++)
            {
                var g = Fonts.GetGlyph(text[i], size);
                if (g.Valid && g.Width > 0)
                {
                    float qx = MathF.Round(spen + g.XOffset), qy = MathF.Round(baseline + g.YOffset) + 1f;
                    Draw.GlyphQuad(new Rect(qx, qy, g.Width, g.Height), new Vector4(g.U0, g.V0, g.U1, g.V1), new Color(0, 0, 0, color.a * 0.55f));
                }
                spen += g.Advance;
            }
        }
        float pen = x;
        for (int i = 0; i < text.Length; i++)
        {
            var g = Fonts.GetGlyph(text[i], size);
            if (g.Valid && g.Width > 0)
            {
                float qx = MathF.Round(pen + g.XOffset), qy = MathF.Round(baseline + g.YOffset);
                Draw.GlyphQuad(new Rect(qx, qy, g.Width, g.Height), new Vector4(g.U0, g.V0, g.U1, g.V1), color);
            }
            pen += g.Advance;
        }
        if (clip) PopClip();
    }

    /// <summary>Draws text clipped/ellipsized to a max width (single line).</summary>
    public static void LabelClipped(Rect r, string text, Color color, TextAlign align = TextAlign.Left, int size = 0)
    {
        if (string.IsNullOrEmpty(text)) return;
        size = ResolveSize(size);
        float maxW = r.width - 2f;
        float w = Fonts.MeasureText(text, size);
        if (w > maxW)
        {
            string cut = text;
            while (cut.Length > 1 && Fonts.MeasureText(cut + "…", size) > maxW) cut = cut.Substring(0, cut.Length - 1);
            text = cut + "…";
            w = Fonts.MeasureText(text, size);
        }
        DrawTextResolved(r, text, color, align, size, true, false, w);
    }

    // ------------------------------------------------------------------ buttons & inline helpers
    static readonly Dictionary<string, Rect> _buttonRects = new();
    /// <summary>Screen rect of a Button with the given explicit id as drawn on the last frame (for automated tests).</summary>
    public static bool TryGetButtonRect(string id, out Rect rect) { rect = default; return id != null && _buttonRects.TryGetValue(id, out rect); }

    public static bool Button(Rect r, string text, bool selected = false, ButtonStyle style = ButtonStyle.Normal, string id = null)
    {
        if (id != null) _buttonRects[id] = r;
        bool hover = Hover(r);
        bool clicked = false;
        string key = id ?? ("btn:" + text + "@" + (int)r.x + "," + (int)r.y);
        if (hover && In.LeftPressed) { _pressedId = key; _pressedFrame = _frame; Pressed(r); }
        if (_pressedId == key && In.LeftReleased) { if (hover) clicked = true; _pressedId = null; }
        bool isPressed = _pressedId == key && In.LeftDown;
        Color bg, border, txt = ColText;
        if (style == ButtonStyle.Flat)
        {
            bg = selected ? ColSelection : (hover ? new Color(1, 1, 1, 0.08f) : new Color(0, 0, 0, 0));
            border = new Color(0, 0, 0, 0);
        }
        else if (style == ButtonStyle.Toolbar)
        {
            bg = isPressed ? ColButtonPressed : (selected ? ColSelection : (hover ? ColButtonHover : new Color(0, 0, 0, 0)));
            border = new Color(0, 0, 0, 0);
        }
        else if (style == ButtonStyle.Primary)
        {
            bg = isPressed ? ColAccent * 0.8f : (hover ? ColAccent * 1.15f : ColAccent);
            border = new Color(0, 0, 0, 0.35f);
        }
        else
        {
            bg = isPressed ? ColButtonPressed : (selected ? ColSelection : (hover ? ColButtonHover : ColButton));
            border = new Color(0, 0, 0, 0.45f);
        }
        Box(r, bg, border, 2f);
        if (!string.IsNullOrEmpty(text)) Label(r, text, txt, TextAlign.Center, 0, true);
        return clicked;
    }
    static string _pressedId; static int _pressedFrame;

    static readonly Dictionary<string, Rect> _toggleRects = new();
    /// <summary>Screen rect of a Toggle with the given explicit id as drawn on the last frame (for automated tests).</summary>
    public static bool TryGetToggleRect(string id, out Rect rect) { rect = default; return id != null && _toggleRects.TryGetValue(id, out rect); }

    public static bool Toggle(Rect r, ref bool value, string id = null)
    {
        if (id != null) _toggleRects[id] = r;
        bool hover = Hover(r);
        bool changed = false;
        if (hover && In.LeftPressed) { value = !value; changed = true; Pressed(r); }
        var box = new Rect(r.x + 1, r.y + (r.height - 14) * 0.5f, 14, 14);
        Box(box, value ? ColAccent : ColField, hover ? new Color(0.55f, 0.62f, 0.7f, 0.9f) : ColFieldBorder, 2f);
        if (value)
        {
            Draw.Line(new Vector2(box.x + 3.2f, box.y + 7.4f), new Vector2(box.x + 6.2f, box.y + 10.8f), 1.8f, Color.white);
            Draw.Line(new Vector2(box.x + 6.2f, box.y + 10.8f), new Vector2(box.x + 11.2f, box.y + 3.8f), 1.8f, Color.white);
        }
        return changed;
    }

    /// <summary>Horizontal slider: click / drag anywhere on the track to set the value. Optional step snaps the value.</summary>
    public static bool Slider(Rect r, ref float value, float min, float max, string id = null, float step = 0f)
    {
        string key = id ?? ("sld@" + (int)r.x + "," + (int)r.y);
        bool changed = false;
        bool hover = Hover(r);
        if (hover && In.LeftPressed) { _dragId = key; Pressed(r); }
        if (_dragId == key && (In.LeftDown || In.LeftPressed))
        {
            float t = Mathf.Clamp01((In.MousePos.x - r.x - 7f) / MathF.Max(1f, r.width - 14f));
            float nv = min + (max - min) * t;
            if (step > 0f) nv = min + MathF.Round((nv - min) / step) * step;
            nv = Mathf.Clamp(nv, min, max);
            if (MathF.Abs(nv - value) > 1e-6f) { value = nv; changed = true; }
        }
        if (_dragId == key && In.LeftReleased) _dragId = null;
        float t01 = max > min ? Mathf.Clamp01((value - min) / (max - min)) : 0f;
        float trackY = r.center.y - 2f;
        var track = new Rect(r.x, trackY, r.width, 4f);
        Draw.Rect(track, ColField, 2f);
        Draw.Border(track, ColFieldBorder, 2f, 1f);
        float thumbCx = r.x + 7f + (r.width - 14f) * t01;
        if (thumbCx > r.x + 2f) Draw.Rect(new Rect(r.x, trackY, thumbCx - r.x, 4f), ColAccent, 2f);
        bool active = _dragId == key || hover;
        var thumb = new Rect(thumbCx - 6f, r.center.y - 8f, 12f, 16f);
        Draw.Rect(thumb, active ? Color.Hex(0xE4E4E4) : Color.Hex(0xC2C2C2), 3f);
        Draw.Border(thumb, Color.Hex(0x161616), 3f, 1f);
        return changed;
    }

    // ------------------------------------------------------------------ text editing core
    static void BeginEdit(string id, string initial, bool numeric)
    {
        _editId = id; _editText = initial ?? ""; _editCaret = _editText.Length; _editNumericMode = numeric ? 1 : 0;
    }
    /// <summary>Starts inline text editing on a TextField with the given id on the next draw (e.g. F2 rename).</summary>
    public static void BeginTextEdit(string id, string initial) => BeginEdit(id, initial ?? "", false);
    public static void CancelEdit() { if (_editId != null) EndEdit(); }
    static void EndEdit() { _editId = null; _editText = ""; }

    static void UpdateEditInput(Rect field)
    {
        string tt = In.TypedText;
        if (tt.Length > 0)
        {
            if (_editNumericMode == 1)
            {
                foreach (char ch in tt) { if ((ch >= '0' && ch <= '9') || ch == '.' || ch == '-' || ch == '+' || ch == 'e' || ch == 'E') { _editText = _editText.Insert(_editCaret, ch.ToString()); _editCaret++; } }
            }
            else
            {
                _editText = _editText.Insert(_editCaret, tt); _editCaret += tt.Length;
            }
        }
        if (In.KeyPressed(UIKey.Backspace) && _editCaret > 0) { _editText = _editText.Remove(_editCaret - 1, 1); _editCaret--; }
        if (In.KeyPressed(UIKey.Delete) && _editCaret < _editText.Length) { _editText = _editText.Remove(_editCaret, 1); }
        if (In.KeyPressed(UIKey.Left)) _editCaret = Math.Max(0, _editCaret - 1);
        if (In.KeyPressed(UIKey.Right)) _editCaret = Math.Min(_editText.Length, _editCaret + 1);
        if (In.KeyPressed(UIKey.Home)) _editCaret = 0;
        if (In.KeyPressed(UIKey.End)) _editCaret = _editText.Length;
    }

    static void DrawEditing(Rect r, Color textColor, bool drawFrame = true)
    {
        if (drawFrame) Box(r, ColField, ColAccent, 2f);
        float clipPad = 3f;
        string shown = _editText;
        float tw = TextWidth(shown, FontSize);
        float scroll = 0;
        if (tw > r.width - 8) scroll = tw - (r.width - 8);
        var textRect = new Rect(r.x + 4, r.y, r.width - 8, r.height);
        Label(new Rect(textRect.x - scroll, textRect.y, tw + 10, textRect.height), shown, textColor, TextAlign.Left, 0, true);
        float caretX = r.x + 4 + TextWidth(shown.Substring(0, Math.Min(_editCaret, shown.Length)), FontSize) - scroll;
        if ((_frame / 30) % 2 == 0) Draw.Rect(new Rect(caretX, r.y + 3, 1, r.height - 6), ColText);
    }

    // ------------------------------------------------------------------ float field (drag + click to edit)
    static readonly Dictionary<string, Rect> _floatFieldRects = new();
    /// <summary>Screen rect of a FloatField with the given explicit id as drawn on the last frame (for automated tests).</summary>
    public static bool TryGetFloatFieldRect(string id, out Rect rect)
    {
        rect = default;
        return id != null && _floatFieldRects.TryGetValue(id, out rect) && rect.width > 0;
    }

    public static bool FloatField(Rect r, ref float value, float dragSpeed = 0.01f, string format = "F2", string id = null, Color? textColor = null)
    {
        string key = id ?? ("ff@" + (int)r.x + "," + (int)r.y);
        if (id != null) _floatFieldRects[id] = r;
        bool changed = false;
        bool hover = Hover(r);
        Color tc = textColor ?? ColText;

        if (_editId == key)
        {
            UpdateEditInput(r);
            DrawEditing(r, tc);
            bool commit = In.KeyPressed(UIKey.Enter) || In.KeyPressed(UIKey.Tab) || In.KeyPressed(UIKey.Escape);
            bool clickOut = In.LeftPressed && !r.Contains(In.MousePos);
            if (commit)
            {
                if (!In.KeyPressed(UIKey.Escape) && float.TryParse(_editText, NumberStyles.Float, CultureInfo.InvariantCulture, out float nv)) { value = nv; changed = true; }
                EndEdit();
            }
            else if (clickOut)
            {
                if (float.TryParse(_editText, NumberStyles.Float, CultureInfo.InvariantCulture, out float nv)) { value = nv; changed = true; }
                EndEdit();
            }
            return changed;
        }

        // drag handling
        if (hover && In.LeftPressed)
        {
            _dragId = key; _dragStartX = In.MousePos.x; _dragStartValue = value; _dragSpeed = dragSpeed; _dragMoved = false;
            Pressed(r);
        }
        if (_dragId == key && In.LeftDown)
        {
            float dx = In.MousePos.x - _dragStartX;
            if (MathF.Abs(dx) > 2f) _dragMoved = true;
            if (_dragMoved)
            {
                float sp = In.Shift ? _dragSpeed * 0.1f : _dragSpeed;
                value = _dragStartValue + dx * sp;
                changed = true;
            }
        }
        if (_dragId == key && In.LeftReleased)
        {
            if (!_dragMoved) { BeginEdit(key, value.ToString(format, CultureInfo.InvariantCulture), true); }
            _dragId = null;
        }
        if (hover && In.DoubleClick && _editId == null) BeginEdit(key, value.ToString(format, CultureInfo.InvariantCulture), true);

        bool active = _dragId == key && _dragMoved;
        Box(r, hover || active ? ColFieldHover : ColField, ColFieldBorder, 2f);
        Label(new Rect(r.x + 4, r.y, r.width - 8, r.height), value.ToString(format, CultureInfo.InvariantCulture), tc, TextAlign.Left, 0, true);
        return changed;
    }

    public static bool Vec3Field(Rect r, ref Vector3 v, float speed = 0.01f, string id = null)
    {
        float gap = 2f;
        float w = (r.width - gap * 2) / 3f;
        bool changed = false;
        for (int i = 0; i < 3; i++)
        {
            var part = new Rect(r.x + i * (w + gap), r.y, w, r.height);
            float val = v[i];
            string key = (id ?? "v3") + "/" + i;
            bool hover = Hover(part) || _editId == key || _dragId == key;
            Box(part, hover ? ColFieldHover : ColField, _editId == key ? ColAccent : ColFieldBorder, 2f);
            Color axis = i == 0 ? Color.Hex(0xE0605A) : i == 1 ? Color.Hex(0x7BD37B) : Color.Hex(0x5B9BD5);
            Color tc = _editId == key ? ColText : axis;
            Label(new Rect(part.x + 3, part.y, 10, part.height), i == 0 ? "X" : i == 1 ? "Y" : "Z", axis, TextAlign.Left, FontSizeSmall);
            var field = new Rect(part.x + 11, part.y, part.width - 12, part.height);
            if (FloatField(field, ref val, speed, "0.###", key, tc)) { v[i] = val; changed = true; }
        }
        return changed;
    }

    static readonly Dictionary<string, Color> _popupColorResults = new();
    static readonly Dictionary<string, Rect> _colorSwatchRects = new();
    static readonly Dictionary<string, Rect> _colorPickerParts = new();
    /// <summary>Screen rect of the colour swatch of a ColorField with the given id as drawn on the last frame (for automated tests).</summary>
    public static bool TryGetColorSwatchRect(string id, out Rect rect)
    {
        rect = default;
        return id != null && _colorSwatchRects.TryGetValue(id, out rect);
    }
    /// <summary>Screen rects of the parts of the open colour picker ("sv", "hue", "alpha", "hex", "preview", "r"/"g"/"b"/"a", "preset:0"..) for automated tests.</summary>
    public static bool TryGetColorPickerPart(string id, string part, out Rect rect)
    {
        rect = default;
        return id != null && part != null && _popup != null && _popup.Id == "color:" + id && _colorPickerParts.TryGetValue(id + "|" + part, out rect);
    }

    // ---- colour conversion helpers (sRGB colour space, hue in 0..1)
    public static Color HsvToRgb(float h, float s, float v, float a = 1f)
    {
        h -= MathF.Floor(h);
        float hh = h * 6f;
        int i = (int)MathF.Floor(hh);
        float f = hh - i;
        float p = v * (1f - s), q = v * (1f - s * f), t = v * (1f - s * (1f - f));
        return (i % 6) switch
        {
            0 => new Color(v, t, p, a),
            1 => new Color(q, v, p, a),
            2 => new Color(p, v, t, a),
            3 => new Color(p, q, v, a),
            4 => new Color(t, p, v, a),
            _ => new Color(v, p, q, a),
        };
    }

    /// <summary>RGB -> HSV. When the colour carries no hue (greys / black) the passed-in hue is kept so dragging never jumps.</summary>
    public static void RgbToHsv(Color c, ref float h, out float s, out float v)
    {
        float max = MathF.Max(c.r, MathF.Max(c.g, c.b)), min = MathF.Min(c.r, MathF.Min(c.g, c.b));
        v = max; float d = max - min;
        s = max <= 1e-6f ? 0f : d / max;
        if (d > 1e-6f)
        {
            if (max == c.r) h = ((c.g - c.b) / d + (c.g < c.b ? 6f : 0f)) / 6f;
            else if (max == c.g) h = ((c.b - c.r) / d + 2f) / 6f;
            else h = ((c.r - c.g) / d + 4f) / 6f;
            h -= MathF.Floor(h);
        }
    }

    sealed class ColorPickerState
    {
        public string Id; public Color Cur, Start; public bool Alpha;
        public float H, S, V; public int Drag; // 0 none, 1 SV, 2 hue, 3 alpha
        public string Hex = "";
        public bool SyncFrom(Color c)
        {
            if (MathF.Abs(c.r - Cur.r) < 1e-4f && MathF.Abs(c.g - Cur.g) < 1e-4f && MathF.Abs(c.b - Cur.b) < 1e-4f && MathF.Abs(c.a - Cur.a) < 1e-4f) return false;
            Cur = c; RgbToHsv(c, ref H, out S, out V);
            return true;
        }
        public void SetHsv(float h, float s, float v)
        {
            H = h - MathF.Floor(h); S = Mathf.Clamp01(s); V = Mathf.Clamp01(v);
            Cur = HsvToRgb(H, S, V, Cur.a);
        }
        public void SetRgb(float r, float g, float b, float a)
        {
            Cur = new Color(Mathf.Clamp01(r), Mathf.Clamp01(g), Mathf.Clamp01(b), Mathf.Clamp01(a));
            RgbToHsv(Cur, ref H, out S, out V);
        }
    }
    static ColorPickerState _picker;
    static void PublishColor(ColorPickerState st) { _popupColorResults[st.Id] = st.Cur; _popupClickConsumed = true; }

    static string HexOf(Color c, bool alpha)
    {
        int r = (int)MathF.Round(Mathf.Clamp01(c.r) * 255f), g = (int)MathF.Round(Mathf.Clamp01(c.g) * 255f), b = (int)MathF.Round(Mathf.Clamp01(c.b) * 255f), a = (int)MathF.Round(Mathf.Clamp01(c.a) * 255f);
        return alpha ? $"{r:X2}{g:X2}{b:X2}{a:X2}" : $"{r:X2}{g:X2}{b:X2}";
    }

    static bool TryParseHex(string text, out Color c, out bool hasAlpha)
    {
        c = Color.white; hasAlpha = false;
        if (string.IsNullOrEmpty(text)) return false;
        string t = text.Trim().TrimStart('#').Replace(" ", "");
        if (t.Length != 6 && t.Length != 8) return false;
        for (int i = 0; i < t.Length; i++) if (!Uri.IsHexDigit(t[i])) return false;
        int r = Convert.ToInt32(t.Substring(0, 2), 16), g = Convert.ToInt32(t.Substring(2, 2), 16), b = Convert.ToInt32(t.Substring(4, 2), 16);
        int a = t.Length == 8 ? Convert.ToInt32(t.Substring(6, 2), 16) : 255;
        hasAlpha = t.Length == 8;
        c = new Color(r / 255f, g / 255f, b / 255f, a / 255f);
        return true;
    }

    public static bool ColorField(Rect r, ref Color c, bool alpha = true, string id = null)
    {
        bool changed = false;
        string cid = id ?? ("col@" + (int)r.x + "," + (int)r.y);
        if (_popupColorResults.TryGetValue(cid, out var pending)) { _popupColorResults.Remove(cid); c = pending; changed = true; }
        if (_picker != null && _picker.Id == cid)
        {
            if (_popup == null) _picker = null;     // closed by the framework (click outside / Esc)
            else _picker.SyncFrom(c);               // keep the picker in sync with external edits / undo
        }
        float sw = 30f, gap = 2f;
        var swatch = new Rect(r.x, r.y, sw, r.height);
        _colorSwatchRects[cid] = swatch;
        bool hover = Hover(swatch);
        Box(swatch, new Color(c.r, c.g, c.b, 1f), hover ? Color.Hex(0x9C9C9C) : ColFieldBorder, 2f);
        Draw.Border(new Rect(swatch.x + 1, swatch.y + 1, swatch.width - 2, swatch.height - 2), new Color(1, 1, 1, 0.14f), 1.5f, 1f);
        if (hover && In.LeftPressed)
        {
            // consume the click BEFORE opening the popup: once a popup exists Hover() is blocked for non-popup widgets,
            // so Pressed() would no longer mark the click as consumed and the framework would close the popup this frame
            Pressed(swatch);
            OpenColorPicker(cid, swatch, c, alpha);
        }
        float fx = swatch.xMax + 4;
        int n = alpha ? 4 : 3;
        float fw = (r.xMax - fx - gap * (n - 1)) / n;
        Span<float> vals = stackalloc float[4] { c.r, c.g, c.b, c.a };
        for (int i = 0; i < n; i++)
        {
            var f = new Rect(fx + i * (fw + gap), r.y, fw, r.height);
            float v = vals[i];
            if (FloatField(f, ref v, 0.004f, "0.##", cid + "/" + i)) { vals[i] = v; changed = true; }
        }
        if (changed)
        {
            c.r = Mathf.Clamp01(vals[0]); c.g = Mathf.Clamp01(vals[1]); c.b = Mathf.Clamp01(vals[2]);
            if (alpha) c.a = Mathf.Clamp01(vals[3]);
        }
        return changed;
    }

    static readonly uint[] ColorPresets =
    {
        0xFFFFFF, 0xD9D9D9, 0x9B9B9B, 0x5A5A5A, 0x2B2B2B, 0x000000, 0xE2524C, 0xFF7A3D,
        0xFFC83D, 0xF2E24C, 0x7BD35E, 0x35B87C, 0x33B5E5, 0x3D7EFF, 0x8B5CFF, 0xFF4DA6,
    };

    static void OpenColorPicker(string cid, Rect anchor, Color initial, bool alpha)
    {
        var st = new ColorPickerState { Id = cid, Start = initial, Cur = initial, Alpha = alpha };
        RgbToHsv(initial, ref st.H, out st.S, out st.V);
        _picker = st;
        const float pad = 10f, width = 236f, svW = 186f, svH = 132f, hueW = 16f, presetsH = 40f;
        float totalH = pad + svH + pad + (alpha ? 12f + pad : 0f) + 22f + 8f + 22f + 10f + presetsH + pad;
        foreach (var k in _colorPickerParts.Keys.Where(k => k.StartsWith(cid + "|")).ToList()) _colorPickerParts.Remove(k);
        OpenPopup("color:" + cid, anchor, width, pr =>
        {
            var bg = new Rect(pr.x, pr.y, width, totalH);
            Draw.Shadow(bg, 5f, 9f, new Color(0, 0, 0, 0.5f));
            Draw.Rect(bg, ColPopup, 5f);
            Draw.Border(bg, ColPopupBorder, 5f, 1f);

            var sv = new Rect(bg.x + pad, bg.y + pad, svW, svH);
            var hue = new Rect(sv.xMax + 8f, sv.y, hueW, svH);
            float y = sv.yMax + pad;
            var ab = alpha ? new Rect(sv.x, y, svW, 12f) : default;
            if (alpha) y += 12f + pad;
            var prevR = new Rect(sv.x, y, 40f, 22f);
            var hexR = new Rect(prevR.xMax + 6f, y, bg.xMax - pad - (prevR.xMax + 6f), 22f);
            y += 22f + 8f;
            int nf = alpha ? 4 : 3;
            float fgap = 4f, fw = (svW - fgap * (nf - 1)) / nf;
            var fieldR = new Rect[nf];
            for (int i = 0; i < nf; i++) fieldR[i] = new Rect(sv.x + i * (fw + fgap), y, fw, 22f);
            _colorPickerParts[cid + "|sv"] = sv; _colorPickerParts[cid + "|hue"] = hue;
            _colorPickerParts[cid + "|alpha"] = ab; _colorPickerParts[cid + "|hex"] = hexR; _colorPickerParts[cid + "|preview"] = prevR;
            string[] fk = alpha ? new[] { "r", "g", "b", "a" } : new[] { "r", "g", "b" };
            for (int i = 0; i < nf; i++) _colorPickerParts[cid + "|" + fk[i]] = fieldR[i];
            y += 22f + 10f;

            // ---------------- pointer interaction (press + drag tracking)
            if (In.LeftPressed)
            {
                if (Hover(sv)) { st.Drag = 1; ConsumeClick(); }
                else if (Hover(hue)) { st.Drag = 2; ConsumeClick(); }
                else if (alpha && Hover(ab)) { st.Drag = 3; ConsumeClick(); }
            }
            if (st.Drag != 0)
            {
                if (In.LeftDown || In.LeftPressed)
                {
                    bool ch = false;
                    if (st.Drag == 1)
                    {
                        float ns = Mathf.Clamp01((In.MousePos.x - sv.x) / sv.width), nv = 1f - Mathf.Clamp01((In.MousePos.y - sv.y) / sv.height);
                        st.SetHsv(st.H, ns, nv); ch = true;
                    }
                    else if (st.Drag == 2)
                    {
                        st.SetHsv(Mathf.Clamp01((In.MousePos.y - hue.y) / hue.height), st.S, st.V); ch = true;
                    }
                    else if (st.Drag == 3)
                    {
                        float na = Mathf.Clamp01((In.MousePos.x - ab.x) / ab.width);
                        st.SetRgb(st.Cur.r, st.Cur.g, st.Cur.b, na); ch = true;
                    }
                    if (ch) PublishColor(st);
                }
                if (!In.LeftDown) st.Drag = 0;
            }

            // ---------------- saturation / value square (interpolated cell mosaic; the UI shader is solid-colour only)
            const int cols = 24, rows = 16;
            for (int j = 0; j < rows; j++)
            {
                float v = 1f - (j + 0.5f) / rows;
                for (int i = 0; i < cols; i++)
                {
                    float s = (i + 0.5f) / cols;
                    var cell = new Rect(sv.x + sv.width * i / cols - 0.6f, sv.y + sv.height * j / rows - 0.6f, sv.width / cols + 1.2f, sv.height / rows + 1.2f);
                    Draw.Rect(cell, HsvToRgb(st.H, s, v, 1f));
                }
            }
            Draw.Border(sv, new Color(0, 0, 0, 0.6f), 0f, 1f);

            // ---------------- hue bar
            const int hueSteps = 24;
            for (int i = 0; i < hueSteps; i++)
            {
                float t = (i + 0.5f) / hueSteps;
                Draw.Rect(new Rect(hue.x, hue.y + hue.height * i / hueSteps - 0.6f, hue.width, hue.height / hueSteps + 1.2f), HsvToRgb(t, 1f, 1f));
            }
            Draw.Border(hue, new Color(0, 0, 0, 0.6f), 0f, 1f);

            // ---------------- alpha bar (checkerboard + transparent -> opaque gradient)
            if (alpha)
            {
                for (int cy = 0; cy * 6 < ab.height; cy++)
                    for (int cx = 0; cx * 6 < ab.width; cx++)
                        Draw.Rect(new Rect(ab.x + cx * 6, ab.y + cy * 6, 6f, 6f), ((cx + cy) & 1) == 0 ? Color.Hex(0xC8C8C8) : Color.Hex(0x808080));
                const int aSteps = 40;
                for (int i = 0; i < aSteps; i++)
                {
                    float t = (i + 0.5f) / aSteps;
                    Draw.Rect(new Rect(ab.x + ab.width * i / aSteps - 0.6f, ab.y, ab.width / aSteps + 1.2f, ab.height), new Color(st.Cur.r, st.Cur.g, st.Cur.b, t));
                }
                Draw.Border(ab, new Color(0, 0, 0, 0.6f), 0f, 1f);
                float ax = ab.x + ab.width * Mathf.Clamp01(st.Cur.a);
                var ah = new Rect(ax - 3f, ab.y - 3f, 6f, ab.height + 6f);
                Draw.Rect(ah, Color.white, 2f);
                Draw.Border(ah, new Color(0, 0, 0, 0.75f), 2f, 1.2f);
            }

            // ---------------- markers (drawn after the bars so they sit on top)
            {
                Vector2 mk = new(sv.x + sv.width * st.S, sv.y + sv.height * (1f - st.V));
                Draw.Ring(mk, 6.5f, new Color(0, 0, 0, 0.6f), 3.6f);
                Draw.Ring(mk, 6.5f, Color.white, 1.8f);
            }
            {
                float hy = hue.y + hue.height * st.H;
                var hh = new Rect(hue.x - 3f, hy - 2.5f, hue.width + 6f, 5f);
                Draw.Rect(hh, Color.white, 2f);
                Draw.Border(hh, new Color(0, 0, 0, 0.75f), 2f, 1.2f);
            }

            // ---------------- current / original preview (split swatch with checkerboard behind for alpha)
            {
                for (int cy = 0; cy * 5 < prevR.height; cy++)
                    for (int cx = 0; cx * 5 < prevR.width; cx++)
                        Draw.Rect(new Rect(prevR.x + cx * 5, prevR.y + cy * 5, 5f, 5f), ((cx + cy) & 1) == 0 ? Color.Hex(0xC8C8C8) : Color.Hex(0x808080));
                Draw.Rect(prevR, st.Cur, 0f);
                Draw.Rect(new Rect(prevR.x, prevR.y, prevR.width * 0.5f, prevR.height), st.Start, 0f);
                Draw.Rect(new Rect(prevR.center.x - 0.5f, prevR.y, 1f, prevR.height), new Color(0, 0, 0, 0.6f));
                Draw.Border(prevR, new Color(0, 0, 0, 0.65f), 3f, 1f);
            }

            // ---------------- hex input
            {
                string hexKey = "cp-hex:" + cid;
                if (!(IsEditing && EditingId == hexKey)) st.Hex = HexOf(st.Cur, alpha);
                string hex = st.Hex;
                if (TextField(hexR, ref hex, alpha ? "RRGGBBAA" : "RRGGBB", hexKey))
                {
                    // 6-digit hex keeps the current alpha; 8-digit hex carries its own alpha
                    if (TryParseHex(hex, out var pc, out bool hexAlpha)) { st.SetRgb(pc.r, pc.g, pc.b, alpha ? (hexAlpha ? pc.a : st.Cur.a) : 1f); PublishColor(st); }
                    st.Hex = HexOf(st.Cur, alpha);
                }
                else st.Hex = hex;
                // live-update when a valid hex is typed? (kept on commit so typing is not fought by reformatting)
            }

            // ---------------- RGBA numeric fields (0..255)
            {
                float[] vals = { st.Cur.r * 255f, st.Cur.g * 255f, st.Cur.b * 255f, st.Cur.a * 255f };
                bool any = false;
                for (int i = 0; i < nf; i++)
                {
                    float v = MathF.Round(vals[i]);
                    if (FloatField(fieldR[i], ref v, 0.5f, "0", "cp-f:" + cid + ":" + i))
                    {
                        float nv = Mathf.Clamp(v, 0f, 255f) / 255f;
                        st.SetRgb(i == 0 ? nv : st.Cur.r, i == 1 ? nv : st.Cur.g, i == 2 ? nv : st.Cur.b, i == 3 ? nv : st.Cur.a);
                        any = true;
                    }
                }
                if (any) PublishColor(st);
            }

            // ---------------- preset swatches
            {
                const int pcCols = 8; const float pw = 24f, ph = 18f, pgap = 3f;
                for (int i = 0; i < ColorPresets.Length; i++)
                {
                    int cx = i % pcCols, cy = i / pcCols;
                    var cell = new Rect(sv.x + cx * (pw + pgap), y + cy * (ph + 4f), pw, ph);
                    _colorPickerParts[cid + "|preset:" + i] = cell;
                    var pc = Color.Hex(ColorPresets[i]);
                    Box(cell, pc, new Color(0, 0, 0, 0.55f), 2f);
                    if (Hover(cell))
                    {
                        Draw.Border(cell.Expand(0.5f), Color.white, 2.5f, 1.4f);
                        if (In.LeftPressed) { ConsumeClick(); st.SetRgb(pc.r, pc.g, pc.b, alpha ? st.Cur.a : 1f); st.Drag = 0; PublishColor(st); }
                    }
                }
            }
        }, totalH);
    }

    // ------------------------------------------------------------------ text field
    public static bool TextField(Rect r, ref string text, string placeholder = "", string id = null)
    {
        string key = id ?? ("tf@" + (int)r.x + "," + (int)r.y);
        bool changed = false;
        bool hover = Hover(r);
        if (_editId == key)
        {
            UpdateEditInput(r);
            DrawEditing(r, ColText);
            bool commit = In.KeyPressed(UIKey.Enter) || In.KeyPressed(UIKey.Tab) || In.KeyPressed(UIKey.Escape);
            bool clickOut = In.LeftPressed && !r.Contains(In.MousePos);
            if (commit || clickOut)
            {
                if (!In.KeyPressed(UIKey.Escape)) { text = _editText; changed = true; }
                EndEdit();
            }
            return changed;
        }
        if (hover && In.LeftPressed) { BeginEdit(key, text ?? "", false); Pressed(r); DrawEditing(r, ColText); return false; }
        Box(r, ColField, ColFieldBorder, 2f);
        if (string.IsNullOrEmpty(text)) Label(new Rect(r.x + 4, r.y, r.width - 8, r.height), placeholder ?? "", ColTextDim.WithAlpha(0.6f));
        else LabelClipped(new Rect(r.x + 4, r.y, r.width - 8, r.height), text, ColText);
        return false;
    }

    /// <summary>Frameless single-line text field (caller draws the box); used by the hierarchy search box.</summary>
    public static bool TextFieldInner(Rect r, ref string text, string placeholder = "", string id = null)
    {
        string key = id ?? ("tfi@" + (int)r.x + "," + (int)r.y);
        if (_editId == key)
        {
            UpdateEditInput(r);
            DrawEditing(r, ColText, false);
            bool commit = In.KeyPressed(UIKey.Enter) || In.KeyPressed(UIKey.Tab) || In.KeyPressed(UIKey.Escape);
            bool clickOut = In.LeftPressed && !r.Contains(In.MousePos);
            if (commit || clickOut)
            {
                bool changed = !In.KeyPressed(UIKey.Escape);
                if (changed) text = _editText;
                EndEdit();
                return changed;
            }
            return false;
        }
        bool hover = Hover(r);
        if (hover && In.LeftPressed) { BeginEdit(key, text ?? "", false); Pressed(r); DrawEditing(r, ColText, false); return false; }
        if (string.IsNullOrEmpty(text)) Label(new Rect(r.x + 2, r.y, r.width - 4, r.height), placeholder ?? "", ColTextDim.WithAlpha(0.6f));
        else LabelClipped(new Rect(r.x + 2, r.y, r.width - 4, r.height), text, ColText);
        return false;
    }

    // ------------------------------------------------------------------ dropdown
    static readonly Dictionary<string, Rect> _dropdownRects = new();
    static readonly Dictionary<string, List<Rect>> _dropdownItems = new();
    /// <summary>Screen rect of a Dropdown field with the given id as drawn on the last frame (for automated tests).</summary>
    public static bool TryGetDropdownRect(string id, out Rect rect)
    {
        rect = default;
        return id != null && _dropdownRects.TryGetValue(id, out rect);
    }
    /// <summary>Screen rect of one popup item of a Dropdown with the given id while its popup is open (for automated tests).</summary>
    public static bool TryGetDropdownItemRect(string id, int index, out Rect rect)
    {
        rect = default;
        if (id == null || !_dropdownItems.TryGetValue(id, out var list) || index < 0 || index >= list.Count) return false;
        rect = list[index];
        return true;
    }

    public static int Dropdown(Rect r, string[] options, int selected, float popupWidth = 0f, string id = null)
    {
        string key = id ?? ("dd@" + (int)r.x + "," + (int)r.y);
        _dropdownRects[key] = r;
        bool hover = Hover(r);
        if (hover && In.LeftPressed)
        {
            Pressed(r);
            int itemH = 20;
            var items = options;
            OpenPopup(key, r, popupWidth > 0 ? popupWidth : r.width, pr =>
            {
                var bg = new Rect(pr.x, pr.y, pr.width, items.Length * itemH + 6);
                Box(bg, ColPopup, ColPopupBorder, 3f);
                var rows = new List<Rect>(items.Length);
                for (int i = 0; i < items.Length; i++)
                {
                    var row = new Rect(bg.x + 2, bg.y + 3 + i * itemH, bg.width - 4, itemH);
                    rows.Add(row);
                    bool rh = Hover(row);
                    if (i == _popupSelectedIndex) Draw.Rect(row, ColSelection, 2f);
                    else if (rh) Draw.Rect(row, new Color(1, 1, 1, 0.08f), 2f);
                    Label(new Rect(row.x + 6, row.y, row.width - 10, row.height), items[i], ColText);
                    if (rh && In.LeftPressed) { _popupResult = i; _popupResultKey = key; _popupClickConsumed = true; RequestPopupClose(); }
                }
                _dropdownItems[key] = rows;
            });
        }
        if (_popupResultKey == key) { selected = _popupResult; _popupResultKey = null; }
        Box(r, hover ? ColFieldHover : ColField, ColFieldBorder, 2f);
        string label = selected >= 0 && selected < options.Length ? options[selected] : "";
        LabelClipped(new Rect(r.x + 5, r.y, r.width - 22, r.height), label, ColText);
        // arrow
        float ax = r.xMax - 11, ay = r.y + r.height * 0.5f - 2;
        Draw.Triangle(new Vector2(ax - 4, ay), new Vector2(ax + 4, ay), new Vector2(ax, ay + 5), ColTextDim);
        return selected;
    }
    static int _popupSelectedIndex = -1, _popupResult = -1; static string _popupResultKey;
    public static void SetPopupSelected(int index) => _popupSelectedIndex = index;

    // ------------------------------------------------------------------ scrolling
    sealed class ScrollState { public float Y, TargetY, ContentH, ViewH; public bool HasBar; public Rect ThumbRect, TrackRect; }
    static readonly Dictionary<string, ScrollState> _scrolls = new();

    /// <summary>Call before drawing scrolled content. Returns current scroll offset; clip is restricted to view. Pair with EndScroll.</summary>
    public static float BeginScroll(string id, Rect view, float contentHeight)
    {
        if (!_scrolls.TryGetValue(id, out var st)) _scrolls[id] = st = new ScrollState();
        float max = MathF.Max(0, contentHeight - view.height);
        if (Hover(view) && In.Wheel != 0) st.Y -= In.Wheel * 42f;
        st.Y = Mathf.Clamp(st.Y, 0, max);
        st.ContentH = contentHeight; st.ViewH = view.height;
        PushClip(view);
        return st.Y;
    }

    public static void EndScroll(string id, Rect view)
    {
        PopClip();
        if (!_scrolls.TryGetValue(id, out var st)) return;
        float max = MathF.Max(0, st.ContentH - view.height);
        st.HasBar = max > 0.5f;
        if (!st.HasBar) { st.ThumbRect = default; st.TrackRect = default; return; }
        const float hitW = 14f; // generous hit zone for the thin visual thumb
        float trackX = view.xMax - 10, trackY = view.y + 1, trackH = view.height - 2;
        Draw.Rect(new Rect(trackX, trackY, 9, trackH), new Color(0, 0, 0, 0.18f), 4f);
        float thumbH = MathF.Max(24f, trackH * (view.height / st.ContentH));
        float thumbY = trackY + (trackH - thumbH) * (st.Y / max);
        var thumb = new Rect(trackX + 1.5f, thumbY, 6, thumbH);
        var track = new Rect(view.xMax - hitW, trackY, hitW, trackH);
        st.ThumbRect = thumb; st.TrackRect = track;
        bool hover = HoverRaw(view);
        bool overBar = hover && In.MousePos.x >= view.xMax - hitW;
        bool overThumb = overBar && In.MousePos.y >= thumbY - 1f && In.MousePos.y <= thumbY + thumbH + 1f;
        Color tc = _scrollDragId == id ? Color.Hex(0xAAAAAA) : (overBar ? Color.Hex(0x8C8C8C) : Color.Hex(0x5E5E5E));
        Draw.Rect(thumb, tc, 3f);
        if (_scrollDragId == id)
        {
            if (!In.LeftDown) _scrollDragId = null;
            else
            {
                float ny = Mathf.Clamp(In.MousePos.y - _scrollDragOff, trackY, trackY + trackH - thumbH);
                st.Y = (ny - trackY) / MathF.Max(1f, trackH - thumbH) * max;
            }
        }
        else if (overBar && In.LeftPressed)
        {
            _scrollDragId = id; _popupClickConsumed = true;
            if (overThumb) _scrollDragOff = In.MousePos.y - thumbY;
            else
            {
                // clicking the track jumps the thumb so it centres on the pointer, then keeps dragging
                float ny = Mathf.Clamp(In.MousePos.y - thumbH * 0.5f, trackY, trackY + trackH - thumbH);
                _scrollDragOff = thumbH * 0.5f;
                st.Y = (ny - trackY) / MathF.Max(1f, trackH - thumbH) * max;
            }
        }
    }
    static string _scrollDragId; static float _scrollDragOff;

    public static ScrollInfo GetScroll(string id) => _scrolls.TryGetValue(id, out var st) ? new ScrollInfo { Y = st.Y, Max = MathF.Max(0, st.ContentH - st.ViewH) } : default;
    /// <summary>Programmatically scrolls a scroll view (clamped to its content).</summary>
    public static void SetScrollY(string id, float y)
    {
        if (_scrolls.TryGetValue(id, out var st)) st.Y = Mathf.Clamp(y, 0, MathF.Max(0, st.ContentH - st.ViewH));
    }
    /// <summary>Screen rects of the scrollbar thumb / track of a scroll view as drawn on the last frame (false when no scrollbar is shown).</summary>
    public static bool TryGetScrollBar(string id, out Rect thumb, out Rect track)
    {
        thumb = default; track = default;
        if (_scrolls.TryGetValue(id, out var st) && st.HasBar) { thumb = st.ThumbRect; track = st.TrackRect; return true; }
        return false;
    }
    public struct ScrollInfo { public float Y, Max; }

    // ------------------------------------------------------------------ cursor helper for stacked layouts
    public struct Cursor
    {
        public Rect Area;
        public float Y;
        public float Spacing;
        public Cursor(Rect area, float spacing = 2f) { Area = area; Y = area.y; Spacing = spacing; }
        public Rect Row(float height) { var r = new Rect(Area.x, Y, Area.width, height); Y += height + Spacing; return r; }
        public Rect Row(float height, float xOffset, float width) { var r = new Rect(Area.x + xOffset, Y, width, height); Y += height + Spacing; return r; }
        public void Space(float px) => Y += px;
        public float Remaining => Area.yMax - Y;
    }
}
