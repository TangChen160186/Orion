using System.Runtime.InteropServices;
using Orion.Assets;
using Orion.UI;

namespace Orion.Editor;

/// <summary>
/// Regression for the *real* input path (--input-test): instead of calling UIInput directly from the script (which runs inside
/// a frame), it posts real Win32 mouse / keyboard messages to the editor window. Silk.NET dispatches them between frames,
/// exactly like physical user input, so event-timing bugs (wheel, F2, typing, popup / dropdown clicks) are reproduced here.
/// </summary>
public sealed partial class EditorApp
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint uCode, uint uMapType);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>Injects a real system-level key press (goes through the same message path as physical keyboard input).</summary>
    static void InjectKey(byte vk)
    {
        byte scan = (byte)MapVirtualKeyW(vk, 0);
        keybd_event(vk, scan, 0, UIntPtr.Zero);
        keybd_event(vk, scan, 2 /* KEYEVENTF_KEYUP */, UIntPtr.Zero);
    }

    const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_MOUSEWHEEL = 0x020A;
    const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_CHAR = 0x0102;

    static IntPtr HtLParam(Vector2 p) => (IntPtr)(((int)MathF.Round(p.y) << 16) | ((int)MathF.Round(p.x) & 0xFFFF));
    void PostMouseMove(Vector2 p) => PostMessageW(_hwnd, WM_MOUSEMOVE, IntPtr.Zero, HtLParam(p));
    void PostMouseDown(Vector2 p) => PostMessageW(_hwnd, WM_LBUTTONDOWN, (IntPtr)1, HtLParam(p));
    void PostMouseUp(Vector2 p) => PostMessageW(_hwnd, WM_LBUTTONUP, IntPtr.Zero, HtLParam(p));
    void PostWheel(Vector2 p, int delta) => PostMessageW(_hwnd, WM_MOUSEWHEEL, (IntPtr)((delta & 0xFFFF) << 16), HtLParam(p)); // lParam is in screen coords for real wheels; our handler ignores it
    void PostKey(uint vk) { PostMessageW(_hwnd, WM_KEYDOWN, (IntPtr)vk, IntPtr.Zero); PostMessageW(_hwnd, WM_KEYUP, (IntPtr)vk, IntPtr.Zero); }
    void PostChar(char c) => PostMessageW(_hwnd, WM_CHAR, (IntPtr)c, IntPtr.Zero);

    int _itPhase = -1, _itFrame, _itFails;

    public void InitInputTest()
    {
        _itPhase = 0; _itFrame = 0; _itFails = 0;
        _gizmoScript = InputTestScript;
        Dock.ResetDefault();
        SceneCollapsed = false; Collapsed.Clear(); HierarchySearch = "";
    }

    void ItCheck(bool cond, string name)
    {
        if (!cond) { _itFails++; Debug.LogError("INPUTTEST FAIL: " + name); }
        else Debug.Log("INPUTTEST ok: " + name);
    }

    void InputTestScript(int frame)
    {
        _itFrame++;
        void Next(int p) { _itPhase = p; _itFrame = 0; }

        switch (_itPhase)
        {
            case 0:
                if (_itFrame < 32) break;
                {
                    var hero = Scene.Find("Hero Torus");
                    if (hero != null) { hero.Tag = "Untagged"; hero.Layer = 0; Select(hero); }
                    Next(1);
                }
                break;

            // ---- 1. real mouse move / click on the Tag dropdown, then pick an item (posted messages are dispatched between frames)
            case 1:
                if (_itFrame < 4) break;
                {
                    if (!Gui.TryGetDropdownRect("go-tag", out var dd)) { ItCheck(false, "Tag dropdown rect available"); Next(99); break; }
                    _itVec = dd.center;
                    PostMouseMove(_itVec);
                    Next(2);
                }
                break;
            case 2:
                if (_itFrame < 3) break;
                ItCheck((Input.MousePos - _itVec).magnitude < 1.5f, $"posted WM_MOUSEMOVE reaches UIInput between frames (mouse={Input.MousePos}, expected={_itVec})");
                PostMouseDown(_itVec);
                Next(3);
                break;
            case 3:
                if (_itFrame < 2) break;
                ItCheck(Gui.PopupOpen, "posted left click on the Tag dropdown opens the popup");
                if (!Gui.TryGetDropdownItemRect("go-tag", 1, out var item)) { ItCheck(false, "Tag dropdown items drawn"); Next(99); break; }
                _itVec = item.center;
                PostMouseMove(_itVec);
                Next(4);
                break;
            case 4:
                if (_itFrame < 3) break;
                PostMouseDown(_itVec);
                Next(5);
                break;
            case 5:
                if (_itFrame < 2) break;
                PostMouseUp(_itVec);
                Next(6);
                break;
            case 6:
                if (_itFrame < 3) break;
                {
                    var h = Scene.Find("Hero Torus");
                    ItCheck(h != null && h.Tag == "Respawn", $"posted clicks pick the second Tag item (tag={h?.Tag})");
                    ItCheck(!Gui.PopupOpen, "dropdown popup closed after the posted click");
                    Next(7);
                }
                break;

            // ---- 2. real F2 + typed characters + Enter rename via posted key messages
            case 7:
                if (_itFrame < 3) break;
                {
                    var hero = Scene.Find("Hero Torus");
                    if (hero != null) { Select(hero); hero.Tag = "Untagged"; hero.Layer = 0; }
                    Input.SetMouse(new Vector2(8, 8));
                    PostKey(0x71); // VK_F2
                    Next(8);
                }
                break;
            case 8:
                if (_itFrame < 3) break;
                ItCheck(RenamingObject != null && Gui.IsEditing && Gui.EditingId == "hier-rename", "posted VK_F2 starts inline rename");
                PostChar('A'); PostChar('b');
                Next(9);
                break;
            case 9:
                if (_itFrame < 3) break;
                ItCheck(Gui.EditingText == "Hero TorusAb", $"posted WM_CHAR characters type into the rename field (editing='{Gui.EditingText}')");
                PostKey(0x0D); // VK_RETURN
                Next(10);
                break;
            case 10:
                if (_itFrame < 3) break;
                ItCheck(RenamingObject == null && Scene.Find("Hero TorusAb") != null, $"posted VK_RETURN commits the rename (Hero TorusAb found={Scene.Find("Hero TorusAb") != null})");
                Next(11);
                break;

            // ---- 3. material inspector texture picker (dropdown-like field with popup list) via posted mouse messages
            case 11:
                if (_itFrame < 3) break;
                {
                    var gold = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                    if (gold == null) { ItCheck(false, "Gold material asset found"); Next(99); break; }
                    var mat0 = AssetDatabase.LoadMaterial(gold.Guid);
                    _itMatBackup = mat0.AlbedoMap;
                    OpenAssetInspector(gold);
                    Next(12);
                }
                break;
            case 12:
                if (_itFrame < 4) break;
                {
                    ItCheck(SelectedAsset != null && SelectedAsset.Name == "Gold", "material asset opened in the Inspector");
                    if (!Panels.TryGetObjectFieldRect("pick-albedo", out var f)) { ItCheck(false, "Albedo Map field rect available"); Next(99); break; }
                    _itField = f;
                    _itVec = new Vector2(f.x + 60, f.center.y);
                    PostMouseMove(_itVec);
                    Next(13);
                }
                break;
            case 13:
                if (_itFrame < 3) break;
                PostMouseDown(_itVec); PostMouseUp(_itVec); // quick click: press + release within the same frame gap
                Next(14);
                break;
            case 14:
                if (_itFrame < 3) break;
                {
                    ItCheck(Gui.PopupOpen, "clicking the Albedo Map field opens the texture list popup");
                    if (!Panels.TryGetMapPickerItemRect("pick-albedo", 1, out var texItem)) { ItCheck(false, "texture list rows drawn"); Next(99); break; }
                    var textures = AssetDatabase.Entries.Where(e => e.Kind == AssetKind.Texture).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
                    _itVec = texItem.center;
                    _itTexGuid = textures.Count > 0 ? textures[0].Guid : "";
                    PostMouseMove(_itVec);
                    Next(15);
                }
                break;
            case 15:
                if (_itFrame < 3) break;
                PostMouseDown(_itVec);
                Next(16);
                break;
            case 16:
                if (_itFrame < 2) break;
                PostMouseUp(_itVec);
                Next(17);
                break;
            case 17:
                if (_itFrame < 3) break;
                {
                    var gold = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
                    var mat = AssetDatabase.LoadMaterial(gold.Guid);
                    ItCheck(!string.IsNullOrEmpty(_itTexGuid) && mat.AlbedoMap == _itTexGuid, $"picking a texture from the list assigns it to the material (albedoMap='{mat.AlbedoMap}', expected='{_itTexGuid}')");
                    ItCheck(!Gui.PopupOpen, "texture popup closed after picking");
                    // restore the material so the test leaves no changes
                    mat.AlbedoMap = _itMatBackup;
                    AssetDatabase.SaveMaterial(gold.Guid, mat);
                    Next(18);
                }
                break;

            // ---- 4. Light Type dropdown in the Inspector (id = component InstanceId + "/type")
            case 18:
                if (_itFrame < 3) break;
                {
                    var lamp = Scene.Find("Amber Point Light");
                    var light = lamp?.GetComponent<Light>();
                    if (light == null) { ItCheck(false, "Amber Point Light found"); Next(99); break; }
                    Select(lamp); Input.SetMouse(new Vector2(8, 8));
                    _itKey = light.InstanceId + "/type";
                    Next(19);
                }
                break;
            case 19:
                if (_itFrame < 4) break;
                {
                    if (!Gui.TryGetDropdownRect(_itKey, out var dd)) { ItCheck(false, "Light Type dropdown rect available"); Next(99); break; }
                    _itVec = dd.center; PostMouseMove(_itVec); PostMouseDown(_itVec); PostMouseUp(_itVec);
                    Next(20);
                }
                break;
            case 20:
                if (_itFrame < 3) break;
                {
                    ItCheck(Gui.PopupOpen, "Light Type dropdown opens from a posted click");
                    if (!Gui.TryGetDropdownItemRect(_itKey, 0, out var litem)) { ItCheck(false, "Light Type items drawn"); Next(99); break; }
                    _itVec = litem.center; PostMouseMove(_itVec); PostMouseDown(_itVec); PostMouseUp(_itVec);
                    Next(21);
                }
                break;
            case 21:
                if (_itFrame < 3) break;
                {
                    var light = Scene.Find("Amber Point Light")?.GetComponent<Light>();
                    ItCheck(light != null && light.Type == LightType.Directional, $"picking 'Directional' changes the Light type (type={light?.Type})");
                    if (light != null) light.Type = LightType.Point;
                    Next(22);
                }
                break;

            // ---- 5. menu bar dropdown (Help -> About): posted click on the menu, then on the item
            case 22:
                if (_itFrame < 3) break;
                {
                    string[] names = { "File", "Edit", "Assets", "GameObject", "Component", "Window", "Help" };
                    float x = 6; float hx = 0, hw = 0;
                    foreach (var n in names)
                    {
                        float w = Gui.TextWidth(n) + 18;
                        if (n == "Help") { hx = x; hw = w; }
                        x += w;
                    }
                    _itMenuX = hx;
                    _itVec = new Vector2(hx + hw * 0.5f, 12f);
                    PostMouseMove(_itVec); PostMouseDown(_itVec); PostMouseUp(_itVec);
                    Next(23);
                }
                break;
            case 23:
                if (_itFrame < 3) break;
                {
                    ItCheck(Gui.PopupOpen, "posted click opens the Help menu");
                    _itVec = new Vector2(_itMenuX + 100f, 52f); // popup top = 37, first item row = 41..63
                    PostMouseMove(_itVec);
                    Next(24);
                }
                break;
            case 24:
                if (_itFrame < 3) break;
                PostMouseDown(_itVec);
                Next(25);
                break;
            case 25:
                if (_itFrame < 2) break;
                PostMouseUp(_itVec);
                Next(26);
                break;
            case 26:
                if (_itFrame < 3) break;
                {
                    bool found = Debug.Entries.Any(l => l.Message != null && l.Message.Contains("C# 3D engine on WebGPU"));
                    ItCheck(found && !Gui.PopupOpen, $"clicking a posted menu item runs its action (log found={found}, popup={Gui.PopupOpen})");
                    Next(99);
                }
                break;

            case 99:
                if (_itFrame < 3) break;
                Debug.Log(_itFails == 0 ? "INPUTTEST RESULT: PASS" : $"INPUTTEST RESULT: FAIL ({_itFails})");
                _window.Close();
                break;
        }
    }

    Vector2 _itVec;
    Rect _itField;
    string _itTexGuid = "", _itMatBackup = "", _itKey = "";
    float _itMenuX;
}
