using Orion.Rendering;
using Silk.NET.Maths;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    // Automated leak / resize regression (--resize-test): measures live GPU textures while idle and while the window is
    // continuously resized, verifying that transient texture pooling and persistent outputs are released properly.
    int _rtPhase = -1, _rtFrame, _rtFails, _rtIdx;
    int _rtTex0, _rtTexMax, _rtErrBase;
    long _rtBytes0, _rtBytesMax;
    static readonly (int w, int h)[] _rtSizes =
    {
        (1500, 860), (1420, 830), (1280, 760), (1024, 640), (1180, 700), (1360, 800), (1600, 900), (900, 620), (1100, 720), (1600, 900)
    };

    public void InitResizeTest()
    {
        _rtPhase = 0; _rtFrame = 0; _rtFails = 0; _rtIdx = 0; _gizmoScript = ResizeScript;
        var hero = Scene.Find("Hero Torus");
        if (hero != null) Select(hero); // keep the selection-outline passes active during the leak check
    }

    void RtCheck(bool cond, string name)
    {
        if (!cond) { _rtFails++; Debug.LogError("RESIZETEST FAIL: " + name); }
        else Debug.Log("RESIZETEST ok: " + name);
    }

    void ResizeScript(int frame)
    {
        _rtFrame++;
        void Next(int p) { _rtPhase = p; _rtFrame = 0; }

        switch (_rtPhase)
        {
            case 0: // wait for startup & thumbnail generation to finish
                if (_rtFrame < 30) break;
                _rtTex0 = Gpu.LiveTextures; _rtTexMax = _rtTex0;
                _rtBytes0 = Gpu.LiveTextureBytes; _rtBytesMax = _rtBytes0;
                _rtErrBase = Gpu.ValidationErrorCount;
                Debug.Log($"RESIZETEST baseline: textures={_rtTex0} bytes={_rtBytes0 / 1048576.0:F1}MB");
                Next(1);
                break;

            case 1: // idle leak check (60 frames)
                if (Gpu.LiveTextures > _rtTexMax) _rtTexMax = Gpu.LiveTextures;
                if (Gpu.LiveTextureBytes > _rtBytesMax) _rtBytesMax = Gpu.LiveTextureBytes;
                if (_rtFrame >= 60)
                {
                    int dTex = Gpu.LiveTextures - _rtTex0;
                    long dBytes = Gpu.LiveTextureBytes - _rtBytes0;
                    RtCheck(dTex <= 1, $"idle: live texture count stable (delta={dTex})");
                    RtCheck(dBytes < 2L * 1024 * 1024, $"idle: live texture memory stable (delta={dBytes / 1048576.0:F2} MB)");
                    Debug.Log($"RESIZETEST after idle: textures={Gpu.LiveTextures} bytes={Gpu.LiveTextureBytes / 1048576.0:F1}MB");
                    Next(2);
                }
                break;

            case 2: // continuously resize the window
                if (Gpu.LiveTextures > _rtTexMax) _rtTexMax = Gpu.LiveTextures;
                if (Gpu.LiveTextureBytes > _rtBytesMax) _rtBytesMax = Gpu.LiveTextureBytes;
                if (_rtFrame % 8 == 0)
                {
                    var sz = _rtSizes[_rtIdx % _rtSizes.Length]; _rtIdx++;
                    try { _window.Size = new Vector2D<int>(sz.w, sz.h); } catch { }
                }
                if (_rtFrame >= _rtSizes.Length * 8 + 12) Next(3);
                break;

            case 3: // settle at the original size and compare with the baseline
                if (Gpu.LiveTextures > _rtTexMax) _rtTexMax = Gpu.LiveTextures;
                if (Gpu.LiveTextureBytes > _rtBytesMax) _rtBytesMax = Gpu.LiveTextureBytes;
                if (_rtFrame < 40) break;
                {
                    int dTex = Gpu.LiveTextures - _rtTex0;
                    long dBytes = Gpu.LiveTextureBytes - _rtBytes0;
                    int errs = Gpu.ValidationErrorCount - _rtErrBase;
                    RtCheck(errs == 0, $"no WebGPU validation errors during resize (count={errs})");
                    RtCheck(dTex <= 4, $"after resize: live texture count bounded (delta={dTex})");
                    RtCheck(dBytes < 16L * 1024 * 1024, $"after resize: live texture memory bounded (delta={dBytes / 1048576.0:F2} MB)");
                    RtCheck(_rtTexMax - _rtTex0 <= 20, $"peak live texture count bounded during resize (peak delta={_rtTexMax - _rtTex0})");
                    RtCheck((_rtBytesMax - _rtBytes0) < 96L * 1024 * 1024, $"peak live texture memory bounded during resize (peak delta={(_rtBytesMax - _rtBytes0) / 1048576.0:F1} MB)");
                    Debug.Log($"RESIZETEST final: textures={Gpu.LiveTextures} peak={_rtTexMax} bytes={Gpu.LiveTextureBytes / 1048576.0:F1}MB peak={_rtBytesMax / 1048576.0:F1}MB errors={Gpu.ValidationErrorCount}");
                    Debug.Log(_rtFails == 0 ? "RESIZETEST RESULT: PASS" : $"RESIZETEST RESULT: FAIL ({_rtFails})");
                    _window.Close();
                }
                break;
        }
    }
}
