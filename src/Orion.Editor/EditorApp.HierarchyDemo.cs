namespace Orion.Editor;

public sealed partial class EditorApp
{
    // Visual demo modes for the hierarchy panel (--demo-hierarchy <n> [--capture file --frames N]):
    //   0 = live search filter with highlighted matches
    //   1 = object context menu (opened by right click)
    //   2 = drag & drop with insertion line indicator (lower edge of a row)
    //   3 = drag & drop with drop-as-child highlight (center of a row)
    //   4 = inline rename editing
    //   5 = multi-selection (Ctrl+click / Shift+click result)
    int _hdMode = -1, _hdFrame; Vector2 _hdFrom, _hdTo; bool _hdPicked;

    public void InitHierarchyDemo(int mode)
    {
        _hdMode = mode; _hdFrame = 0; _hdPicked = false;
        _gizmoScript = HierarchyDemoScript;
        Dock.ResetDefault(); SceneCollapsed = false; Collapsed.Clear(); HierarchySearch = "";
        var gold = Scene.Find("Ball Gold");
        if (gold != null) Select(gold);
    }

    void HierarchyDemoScript(int frame)
    {
        _hdFrame++;
        if (_hdFrame < 34) return;
        if (_hdFrame == 34)
        {
            // one frame after reset so the row rects reflect the default layout
            switch (_hdMode)
            {
                case 0:
                    Input.SetMouse(new Vector2(8, 8));
                    HierarchySearch = "ball";
                    break;
                case 1:
                    {
                        var hc = Scene.Find("Hover Cube");
                        if (hc != null && Panels.TryGetRowRect(hc, out var row)) Input.SetMouse(new Vector2(row.x + 100, row.center.y));
                        break;
                    }
                case 2:
                case 3:
                    {
                        var hc = Scene.Find("Hover Cube");
                        if (hc != null && Panels.TryGetRowRect(hc, out var srcRow))
                        {
                            _hdFrom = new Vector2(srcRow.x + 100, srcRow.center.y);
                            if (_hdMode == 2)
                            {
                                var chrome = Scene.Find("Ball Chrome");
                                if (chrome != null && Panels.TryGetRowRect(chrome, out var tRow)) _hdTo = new Vector2(tRow.x + 100, tRow.y + 16.5f);
                            }
                            else
                            {
                                var ms = Scene.Find("Material Showcase");
                                if (ms != null && Panels.TryGetRowRect(ms, out var tRow)) _hdTo = new Vector2(tRow.x + 100, tRow.center.y);
                            }
                            Input.SetMouse(_hdFrom);
                            _hdPicked = true;
                        }
                        break;
                    }
                case 4:
                    {
                        var hero = Scene.Find("Hero Torus");
                        if (hero != null) { Select(hero); StartRename(hero); }
                        break;
                    }
                case 5:
                    {
                        var chrome = Scene.Find("Ball Chrome");
                        var blue = Scene.Find("Ball Matte Blue");
                        if (chrome != null && blue != null)
                        {
                            var sel = new List<GameObject> { Scene.Find("Ball Gold"), chrome, Scene.Find("Ball Copper"), blue };
                            SelectMany(sel, chrome);
                        }
                        Input.SetMouse(new Vector2(8, 8));
                        break;
                    }
            }
            return;
        }
        switch (_hdMode)
        {
            case 1:
                if (_hdFrame == 36) Input.MouseDown(1);
                else if (_hdFrame == 37) Input.MouseUp(1);
                break;
            case 2:
            case 3:
                if (!_hdPicked) break;
                if (_hdFrame == 36) Input.MouseDown(0);
                else if (_hdFrame >= 37 && _hdFrame <= 52)
                {
                    float t = Mathf.Clamp01((_hdFrame - 37) / 12f);
                    Input.SetMouse(Vector2.Lerp(_hdFrom, _hdTo, t));
                }
                else if (_hdFrame > 52) Input.SetMouse(_hdTo); // keep hovering with the button held so the indicator stays on screen
                break;
            case 4:
                if (_hdFrame == 36) Input.Char('_');
                else if (_hdFrame == 38) { Input.Char('B'); Input.Char('o'); Input.Char('s'); Input.Char('s'); }
                break;
        }
    }
}
