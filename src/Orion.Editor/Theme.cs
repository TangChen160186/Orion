using Orion.UI;

namespace Orion.Editor;

/// <summary>Unity-like dark tool theme palette (flat, dense, utilitarian).</summary>
public static class Theme
{
    public static readonly Color BgWindow = Color.Hex(0x383838);
    public static readonly Color BgPanel = Color.Hex(0x2B2B2B);
    public static readonly Color BgPanelDark = Color.Hex(0x242424);
    public static readonly Color BgTabBar = Color.Hex(0x3A3A3A);
    public static readonly Color BgTabInactive = Color.Hex(0x363636);
    public static readonly Color BgTabHover = Color.Hex(0x404040);
    public static readonly Color BgTabActive = Color.Hex(0x2B2B2B);
    public static readonly Color BgToolbar = Color.Hex(0x383838);
    public static readonly Color BgMenu = Color.Hex(0x323232);
    public static readonly Color BgHeader = Color.Hex(0x3D3D3D);
    public static readonly Color BgRowEven = Color.Hex(0x2E2E2E);
    public static readonly Color BgRowOdd = Color.Hex(0x292929);
    public static readonly Color Border = Color.Hex(0x1A1A1A);
    public static readonly Color BorderLight = Color.Hex(0x4A4A4A);
    public static readonly Color BorderSoft = Color.Hex(0x3C3C3C);
    public static readonly Color Text = Color.Hex(0xD4D4D4);
    public static readonly Color TextBright = Color.Hex(0xEDEDED);
    public static readonly Color TextDim = Color.Hex(0x979797);
    public static readonly Color TextDisabled = Color.Hex(0x6A6A6A);
    public static readonly Color DefaultAccent = Color.Hex(0x3B82D6);
    public static readonly Color DefaultSelection = Color.Hex(0x2C5D87);
    public static readonly Color SelectionText = Color.Hex(0xFFFFFF);
    public static readonly Color Hover = Color.Hex(0x404040);
    public static readonly Color Blue = Color.Hex(0x4A90E2);
    public static readonly Color Green = Color.Hex(0x54B45A);
    public static readonly Color Orange = Color.Hex(0xFF8A1E);
    public static readonly Color Red = Color.Hex(0xE0605A);
    public static readonly Color Yellow = Color.Hex(0xE8C35A);
    public static readonly Color HighlightText = Color.Hex(0xFFD866);

    // ---- style-driven colours (editable from the Editor Style settings window, persisted in Library/EditorSettings.json)
    public static Color Accent { get; private set; } = DefaultAccent;
    public static Color Selection { get; private set; } = DefaultSelection;
    public static Color AccentLine { get; private set; } = Color.Lerp(DefaultAccent, Color.white, 0.25f);

    /// <summary>Default editor style: 12px UI font, Unity-like blue accent and selection.</summary>
    public const int DefaultFontSize = 12;

    /// <summary>Selection highlight that matches an accent colour (used when an accent preset is picked).</summary>
    public static Color SelectionFromAccent(Color accent) => new(accent.r * 0.72f, accent.g * 0.72f, accent.b * 0.72f, 1f);

    /// <summary>Applies the editable style settings (font size + accent / selection colours) and re-pushes the widget palette.</summary>
    public static void ApplyStyle(int fontSize, Color accent, Color selection)
    {
        Accent = new Color(accent.r, accent.g, accent.b, 1f);
        Selection = new Color(selection.r, selection.g, selection.b, 1f);
        AccentLine = Color.Lerp(Accent, Color.white, 0.28f);
        Gui.FontSize = DefaultFontSize;
        Gui.FontSizeSmall = DefaultFontSize - 1;
        Gui.TextScale = Mathf.Clamp(fontSize, 10, 16) / (float)DefaultFontSize;
        Apply();
    }

    public static void Apply()
    {
        Gui.ColText = Text;
        Gui.ColTextDim = TextDim;
        Gui.ColField = Color.Hex(0x1C1C1C);
        Gui.ColFieldBorder = Color.Hex(0x121212);
        Gui.ColFieldHover = Color.Hex(0x262626);
        Gui.ColButton = Color.Hex(0x4A4A4A);
        Gui.ColButtonHover = Color.Hex(0x585858);
        Gui.ColButtonPressed = Color.Hex(0x383838);
        Gui.ColAccent = Accent;
        Gui.ColSelection = Selection;
        Gui.ColPanel = BgPanel;
        Gui.ColPopup = Color.Hex(0x383838);
        Gui.ColPopupBorder = Color.Hex(0x1C1C1C);
        Gui.FontSize = DefaultFontSize;
        Gui.FontSizeSmall = DefaultFontSize - 1;
    }
}
