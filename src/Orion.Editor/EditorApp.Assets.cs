using Orion.Assets;

namespace Orion.Editor;

/// <summary>
/// Project panel selection vs. Inspector focus:
///  - single click in the Project panel only highlights the asset there (Inspector keeps its current content);
///  - double click in the Project panel opens the asset in the Inspector;
///  - clicking an asset reference slot in the Inspector "pings" the asset: the Project panel jumps to its folder,
///    activates, highlights and flashes the asset cell.
/// </summary>
public sealed partial class EditorApp
{
    /// <summary>Asset highlighted in the Project panel (single click or ping). Independent from the Inspector.</summary>
    public AssetEntry ProjectSelected { get; private set; }
    /// <summary>Asset that receives the pulsing "ping" highlight in the Project panel.</summary>
    public AssetEntry PingEntry { get; private set; }
    public double PingStart { get; private set; } = -100;
    public const double PingDuration = 1.4;
    public bool ProjectRevealPending;   // ask the Project grid to scroll the highlighted/pinged cell into view

    public static string ParentFolderOf(string relPath)
    {
        if (string.IsNullOrEmpty(relPath)) return "Assets";
        int i = relPath.LastIndexOf('/');
        return i > 0 ? relPath[..i] : "Assets";
    }

    /// <summary>Single click in the Project panel: only highlights the asset in the Project panel; the Inspector keeps its content.</summary>
    public void SelectProjectAsset(AssetEntry e)
    {
        ProjectSelected = e;
        ProjectRevealPending = e != null;
    }

    /// <summary>Opens an asset in the Inspector (double click in the Project panel, or right after creating a new asset).</summary>
    public void OpenAssetInspector(AssetEntry e)
    {
        if (e == null) { SelectedAsset = null; return; }
        if (e.IsFolder) return;
        SelectedAsset = e;
        SelectedObject = null;
        Selection.Clear();
        ProjectSelected = e;
        ProjectRevealPending = true;
    }

    /// <summary>Ping: activates the Project panel, switches it to the asset's folder (clearing the search filter), highlights the
    /// asset and starts the flashing reveal highlight. The Inspector is not touched.</summary>
    public void PingAsset(string guid)
    {
        var e = string.IsNullOrEmpty(guid) ? null : AssetDatabase.GetEntry(guid);
        if (e == null) return;
        Dock.OpenPanel("project");
        Dock.Activate("project");
        ProjectSelected = e;
        ProjectSearch = "";
        ProjectFolder = ParentFolderOf(e.RelativePath);
        PingEntry = e;
        PingStart = Time;
        ProjectRevealPending = true;
    }

    public void PingAsset(AssetEntry e) => PingAsset(e?.Guid);

    /// <summary>0..1 progress of the ping flash (1 = finished / not pinging).</summary>
    public float PingProgress(AssetEntry e)
    {
        if (e == null || PingEntry == null || !ReferenceEquals(e, PingEntry)) return 1f;
        float t = (float)((Time - PingStart) / PingDuration);
        return t < 0f || t > 1f ? 1f : t;
    }
}
