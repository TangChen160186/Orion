using Orion.Assets;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    // Visual demo modes for Project panel / Inspector asset selection (--demo-project <n> --capture <png> --frames N):
    //   0 = clicking a material slot in the Inspector pings "Copper" in the Project panel (tab + folder switch, amber flash, Inspector unchanged)
    //   1 = single click on "Gold" in the Project panel: highlight only, Inspector keeps showing Hero Torus
    //   2 = double click on "Gold" in the Project panel: Gold opens in the Inspector (material editor)
    int _pdMode = -1, _pdFrame;

    public void InitProjectDemo(int mode)
    {
        _pdMode = mode; _pdFrame = 0;
        _gizmoScript = ProjectDemoScript;
        Dock.ResetDefault();
        ResetSceneCamera(new Vector3(0f, 1.35f, 1f), -7f, 12f, 11.2f);
        var hero = Scene.Find("Hero Torus");
        if (hero != null) Select(hero);
        ProjectFolder = "Assets/Materials"; ProjectSearch = "";
    }

    void ProjectDemoScript(int frame)
    {
        _pdFrame++;
        if (_pdMode == 3)
        {
            // 3 = open the Material slot's asset picker dropdown (click the field with synthetic input)
            if (_pdFrame == 40 && Panels.TryGetObjectFieldRect("material", out var mf)) Input.SetMouse(mf.center);
            if (_pdFrame == 42) Input.MouseDown(0);
            if (_pdFrame == 43) Input.MouseUp(0);
            return;
        }
        if (_pdFrame >= 30) Input.SetMouse(new Vector2(8, 8));
        if (_pdFrame < 36) return;
        if (_pdFrame == 36)
        {
            var gold = AssetDatabase.Entries.FirstOrDefault(e => e.Name == "Gold");
            switch (_pdMode)
            {
                case 0:
                    // browse another folder / another bottom tab first, then the ping must switch back to the Project panel + Materials
                    Dock.Activate("console");
                    ProjectFolder = "Assets/Models";
                    break;
                case 1:
                    if (gold != null) SelectProjectAsset(gold);
                    break;
                case 2:
                    if (gold != null) { SelectProjectAsset(gold); OpenAssetInspector(gold); }
                    break;
            }
            return;
        }
        if (_pdMode == 0 && _pdFrame == 40) PingAsset(GuidOf("Copper"));
    }
}
